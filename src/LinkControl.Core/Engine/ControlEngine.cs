using System.Collections.Concurrent;
using LinkControl.Core.Devices;
using LinkControl.Core.Devices.Controllers;
using LinkControl.Core.Devices.Memory;
using LinkControl.Core.Devices.Link;
using LinkControl.Core.Devices.Psu;
using LinkControl.Core.Diagnostics;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;
using LinkControl.Core.Profiles;
using LinkControl.Core.Sensors;

namespace LinkControl.Core.Engine;

/// <param name="Serial">Unique device key: the LINK device serial, or "{controller serial}:fan3" for controller channels.</param>
/// <param name="Parent">The controller the device hangs off ("iCUE LINK" for hub devices).</param>
public sealed record DeviceState(
    byte Channel, string Serial, string Name, LinkKind Kind, int LedCount,
    int? Rpm, double? TempC, int Duty, Rgb[] Colors, bool HasTempSensor, string Parent = "iCUE LINK",
    string? ModelName = null)
{
    /// <summary>Name as the device reports it; differs from <see cref="Name"/> when the user renamed it.</summary>
    public string Model => ModelName ?? Name;
    public bool IsRenamed => ModelName is not null && ModelName != Name;
}

public sealed record ControllerInfo(string Name, string Firmware, string Serial, int Channels, int Probes);

public sealed record EngineSnapshot(
    DateTime Time,
    bool HubConnected, string HubName, string HubFirmware,
    IReadOnlyList<DeviceState> Devices,
    string? PsuName, PsuStatus? Psu,
    double? CpuTemp, double? GpuTemp, double? CpuLoad, double? GpuLoad, double? CoolantTemp,
    IReadOnlyList<SensorValue> Temperatures,
    bool FailSafe, string? FailSafeReason,
    string ProfileName,
    CpuDetails? Cpu, GpuDetails? Gpu, MemoryDetails? Memory,
    IReadOnlyList<HardwareInfo> Hardware,
    bool PawnIoInstalled,
    IReadOnlyList<ControllerInfo> Controllers,
    string? PsuModel = null,
    IReadOnlyList<string>? ConflictingSoftware = null,
    IReadOnlyList<string>? BusyDevices = null,
    bool CanTakeOverHub = false)
{
    /// <summary>Other Corsair software (iCUE, ...) is running, so LinkControl has handed the devices back and is waiting.</summary>
    public bool Paused => ConflictingSoftware is { Count: > 0 };

    /// <summary>Any cooling hardware (LINK hub or another controller) is connected.</summary>
    public bool AnyCoolingConnected => HubConnected || Controllers.Count > 0;
}

/// <summary>
/// Owns the hardware. Cooling loop (1 Hz): sensors -> curves -> duties. Lighting loop (~30 fps): effects -> LEDs.
/// Fail-safes: missing sensor => that channel 100%; coolant above critical => everything 100%;
/// on stop/crash the hub and PSU are handed back to hardware control.
/// </summary>
public sealed class ControlEngine : IDisposable
{
    private const int MaxLog = 300;

    private readonly bool _demo;
    private readonly ConcurrentQueue<string> _log = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _deviceLock = new();
    private readonly Dictionary<byte, int> _duty = [];
    private readonly Dictionary<byte, ChannelReading> _readings = [];
    private Dictionary<byte, Rgb[]> _colors = [];

    private ILinkHub? _hub;
    private IPsu? _psu;
    private ISystemSensors? _sensors;
    private Profile _profile;
    private volatile bool _lightingDirty = true;
    private double _criticalC;
    private bool _critical;
    private PsuStatus? _psuStatus;
    private string? _psuName;
    private DateTime _lastDutyWrite;
    private Thread? _coolingThread, _lightingThread;
    private bool _pawnIo;
    private bool _stopped;

    // Commander PRO / CORE family and Lighting Node controllers, keyed by "PID:serial".
    private readonly Dictionary<string, ControllerSlot> _controllers = [];
    private IReadOnlyList<SensorValue> _probeTemps = [];
    private Dictionary<string, int> _ledCounts;
    private bool _coreLighting;
    private bool _rgbMemory;
    private Dictionary<string, int> _adapters;
    private bool _memoryScanned;
    private const string MemoryKey = "DRAM";

    // Other software driving the same hardware (see ConflictingSoftware). While any runs, every device is released.
    private IReadOnlyList<string> _conflicts = [];
    // A hub that refuses software control is left alone for a while instead of being retried every 5 s.
    private DateTime _hubRetryAt = DateTime.MinValue;
    private bool _hubRefusedLogged;
    // Devices left alone because another program has them open or in control, keyed by device; value is shown to the user.
    private readonly Dictionary<string, string> _busy = [];
    private const string HubBusyKey = "hub", PsuBusyKey = "psu";
    // The hub was found in software mode set by something else; the user can choose to take it over.
    private bool _hubControlledElsewhere;
    private volatile bool _takeOverHub;
    // Marks "LinkControl has the hub in software mode", so after a crash the next start knows that mode was its own.
    private readonly string? _hubMarker;

    /// <summary>Finds conflicting software; replaceable for tests. Demo mode has no real hardware to protect.</summary>
    internal Func<IReadOnlyList<string>> ConflictCheck { get; set; }

    private sealed class ControllerSlot(ICoolingController controller)
    {
        public ICoolingController C { get; } = controller;
        public ControllerStatus? Status { get; set; }
        public Dictionary<string, int> Duty { get; } = [];
        public Dictionary<string, Rgb[]> Colors { get; set; } = [];
        public byte[]? LastFrame { get; set; }
        public DateTime LastWrite { get; set; }
    }

    public ControlEngine(Profile profile, AppSettings settings, bool? demo = null)
    {
        _profile = profile.Clone();
        _demo = demo ?? settings.DemoMode;
        _criticalC = settings.CriticalCoolantC;
        _ledCounts = new(settings.ArgbLedCounts);
        _coreLighting = settings.CommanderCoreLighting;
        _rgbMemory = settings.RgbMemory;
        _adapters = new(settings.LinkAdapters);
        _names = new(settings.DeviceNames);
        ConflictCheck = _demo ? () => [] : ConflictingSoftware.Running;
        _hubMarker = _demo ? null : Path.Combine(AppPaths.DataDir, "link-hub-in-use");
    }

    /// <summary>
    /// "Take control anyway": use the LINK hub even though it's in software mode that LinkControl didn't set, for when
    /// that mode was left behind by a program that's no longer running.
    /// </summary>
    public void TakeOverHub()
    {
        _takeOverHub = true;
        _hubRetryAt = DateTime.MinValue;
        Log("Taking over the LINK hub at the user's request");
    }

    private void SetBusy(string key, string message)
    {
        if (_busy.TryGetValue(key, out var old) && old == message) return;
        _busy[key] = message;
        Log($"{message}: not connecting to it");
    }

    private void ClearBusy(string key) => _busy.Remove(key);

    private void MarkHub(bool inUse)
    {
        if (_hubMarker is null) return;
        try
        {
            if (inUse) File.WriteAllText(_hubMarker, DateTime.Now.ToString("O"));
            else File.Delete(_hubMarker);
        }
        catch { /* best effort */ }
    }

    public event Action<EngineSnapshot>? Updated;
    public event Action<string>? Logged;

    public IReadOnlyCollection<string> LogLines => _log.ToArray();
    public EngineSnapshot? Latest { get; private set; }

    public void Start()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => Stop();
        _coolingThread = new Thread(CoolingLoop) { IsBackground = true, Name = "Cooling" };
        _lightingThread = new Thread(LightingLoop) { IsBackground = true, Name = "Lighting" };
        _coolingThread.Start();
        _lightingThread.Start();
    }

    /// <summary>Apply an edited or newly selected profile. The engine keeps its own copy.</summary>
    public void ApplyProfile(Profile profile)
    {
        var previous = Volatile.Read(ref _profile);
        Volatile.Write(ref _profile, profile.Clone());
        _lightingDirty = true;
        _lastDutyWrite = DateTime.MinValue;
        if (previous.Name != profile.Name) Log($"Profile: {profile.Name}");
    }

    public void ApplySettings(AppSettings s)
    {
        _criticalC = s.CriticalCoolantC;
        _names = new(s.DeviceNames);
        lock (_deviceLock)
        {
            // LED counts apply live to ports the device can't detect.
            _ledCounts = new(s.ArgbLedCounts);
            foreach (var slot in _controllers.Values)
                foreach (var ch in slot.C.Channels.Where(c => c.Kind == LinkKind.LedStrip))
                    if (_ledCounts.TryGetValue(ch.Id, out var n) && n != ch.LedCount)
                    {
                        slot.C.SetLedCount(ch.Id, n);
                        slot.LastFrame = null;
                    }

            // Switching Commander CORE lighting needs a reconnect; the cooling loop reopens it within 5 s.
            if (s.CommanderCoreLighting != _coreLighting)
            {
                _coreLighting = s.CommanderCoreLighting;
                foreach (var key in _controllers.Keys.Where(IsCommanderCore).ToList()) DisconnectController(key);
                Log($"Commander CORE lighting {(_coreLighting ? "on" : "off")}");
            }

            if (!s.LinkAdapters.OrderBy(kv => kv.Key).SequenceEqual(_adapters.OrderBy(kv => kv.Key)))
            {
                var changed = s.LinkAdapters.Where(kv => _adapters.GetValueOrDefault(kv.Key, 0) != kv.Value)
                    .Concat(_adapters.Where(kv => !s.LinkAdapters.ContainsKey(kv.Key)).Select(kv => KeyValuePair.Create(kv.Key, 0)))
                    .ToList();
                _adapters = new(s.LinkAdapters);
                if (_hub is { } hub) ApplyAdapters(hub, changed.Select(kv => kv.Key).ToHashSet());
            }

            if (s.RgbMemory != _rgbMemory)
            {
                _rgbMemory = s.RgbMemory;
                DisconnectController(MemoryKey);
                _memoryScanned = false;
                Log($"RGB memory {(_rgbMemory ? "on" : "off")}");
            }
        }
        _lightingDirty = true;
    }

    private static bool IsCommanderCore(string key) =>
        int.TryParse(key.Split(':')[0], System.Globalization.NumberStyles.HexNumber, null, out var pid)
        && ControllerCatalog.Find(pid)?.Family == ControllerFamily.CommanderCore;

    /// <summary>Re-open the hardware sensors, e.g. after the PawnIO driver was installed.</summary>
    public void ReloadSensors()
    {
        lock (_deviceLock)
        {
            DisconnectController(MemoryKey);   // its SMBus belongs to the sensors being closed
            _memoryScanned = false;
            _sensors?.Dispose();
            _sensors = null;
        }
        Log("Reloading system sensors");
    }

    public void Stop()
    {
        lock (_deviceLock)
        {
            if (_stopped) return;
            _stopped = true;
        }
        _cts.Cancel();
        _coolingThread?.Join(2000);
        _lightingThread?.Join(2000);
        lock (_deviceLock)
        {
            DisconnectHub();
            foreach (var key in _controllers.Keys.ToList()) DisconnectController(key);
            try { _psu?.SetFanHardwareMode(); } catch { }
            _psu?.Dispose();
            _psu = null;
            _sensors?.Dispose();
            _sensors = null;
        }
    }

    public void Dispose() => Stop();

    // ---------------------------------------------------------------- cooling

    private void CoolingLoop()
    {
        var ct = _cts.Token;
        DateTime nextConnect = DateTime.MinValue, nextConflictCheck = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try
            {
                if (DateTime.UtcNow >= nextConflictCheck)
                {
                    CheckConflicts();
                    nextConflictCheck = DateTime.UtcNow.AddSeconds(2);
                }
                if (DateTime.UtcNow >= nextConnect)
                {
                    EnsureConnected();
                    nextConnect = DateTime.UtcNow.AddSeconds(5);
                }
                Tick();
            }
            catch (Exception ex)
            {
                LogError($"Cooling loop error", ex);
            }
            var wait = TimeSpan.FromSeconds(1) - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero) ct.WaitHandle.WaitOne(wait);
        }
    }

    /// <summary>
    /// Hand every device back to hardware control as soon as iCUE (or similar) appears, and reconnect once it's gone.
    /// Two programs driving one LINK hub can leave it refusing all control, even across power cycles.
    /// </summary>
    internal void CheckConflicts()
    {
        IReadOnlyList<string> found;
        try { found = ConflictCheck(); }
        catch { found = []; }
        bool was = _conflicts.Count > 0;
        _conflicts = found;
        if (found.Count > 0)
        {
            if (!was) Log($"{string.Join(", ", found)} running: Corsair devices handed back to hardware control until it's closed");
            lock (_deviceLock) ReleaseDevices();
        }
        else if (was) Log("Other Corsair software closed: reconnecting");
    }

    private void ReleaseDevices()
    {
        if (_hub is not null) DisconnectHub();
        foreach (var key in _controllers.Keys.ToList()) DisconnectController(key);
        if (_psu is not null)
        {
            try { _psu.SetFanHardwareMode(); } catch { }
            _psu.Dispose();
            _psu = null;
            _psuStatus = null;
        }
        _memoryScanned = false;   // scan again on reconnect
    }

    private void EnsureConnected()
    {
        lock (_deviceLock)
        {
            if (_stopped) return;
            if (_sensors is null)
            {
                _pawnIo = _demo || PawnIoDriver.IsInstalled;
                if (!_pawnIo) Log("PawnIO driver not installed: CPU temperature/power and motherboard sensors unavailable");
                try { _sensors = _demo ? new SimulatedSensors() : new LhmSensors(); }
                catch (Exception ex) { LogError($"System sensors unavailable", ex); _sensors = new NullSensors(); }
            }

            // Leave the hardware alone while other Corsair software runs.
            if (_conflicts.Count > 0) return;

            if (_hub is null && DateTime.UtcNow >= _hubRetryAt)
            {
                ILinkHub? hub = null;
                try
                {
                    if (_demo) hub = new SimulatedLinkHub();
                    else if (DeviceScanner.FindLinkHub() is { } dev)
                        hub = new LinkHub(HidSharpTransport.Open(dev), Log)
                        {
                            // Software mode left by our own earlier session (crash) or the user's say-so: take it.
                            TakeOver = _takeOverHub || (_hubMarker is not null && File.Exists(_hubMarker)),
                        };
                    else { ClearBusy(HubBusyKey); _hubControlledElsewhere = false; }
                    if (hub is not null)
                    {
                        hub.Open();
                        _hub = hub;
                        MarkHub(true);
                        _takeOverHub = false;
                        _hubControlledElsewhere = false;
                        ClearBusy(HubBusyKey);
                        ApplyAdapters(hub, only: null);
                        _duty.Clear();
                        _lastDutyWrite = DateTime.MinValue;
                        _lightingDirty = true;
                        Log($"Connected: {hub.Name} ({hub.Devices.Count} devices)");
                        _hubRefusedLogged = false;
                        // Black frame first; QX+RX chains misbehave without the gap.
                        hub.WriteColors(new byte[hub.Devices.Sum(d => d.LedCount) * 3]);
                        Thread.Sleep(40);
                    }
                }
                catch (DeviceInUseException)
                {
                    SetBusy(HubBusyKey, "The LINK hub is open in another program");
                    CloseFailedHub(hub);
                }
                catch (HubControlledElsewhereException)
                {
                    SetBusy(HubBusyKey, "The LINK hub is being controlled by another program");
                    _hubControlledElsewhere = true;
                    CloseFailedHub(hub);
                }
                catch (HubRefusedException ex)
                {
                    // Don't keep poking a hub that's in a fault state or controlled by something else.
                    if (!_hubRefusedLogged) Log(ex.Message + " Trying again every minute.");
                    _hubRefusedLogged = true;
                    _hubRetryAt = DateTime.UtcNow.AddMinutes(1);
                    _busy[HubBusyKey] = $"The LINK hub refuses control (hardware error {ex.Status})";
                    CloseFailedHub(hub);
                }
                catch (Exception ex)
                {
                    LogError($"LINK hub connect failed", ex);
                    CloseFailedHub(hub);
                }
            }

            if (_psu is null)
            {
                try
                {
                    IPsu? psu = null;
                    if (_demo) psu = new SimulatedPsu();
                    else if (DeviceScanner.FindPsus().FirstOrDefault() is { Device: not null } p)
                        psu = new HxiPsu(HidSharpTransport.Open(p.Device), p.Model);
                    else ClearBusy(PsuBusyKey);
                    if (psu is not null)
                    {
                        psu.Initialize();
                        _psu = psu;
                        ClearBusy(PsuBusyKey);
                        _psuName = psu.Name;
                        Log($"Connected: {psu.Name}");
                    }
                }
                catch (DeviceInUseException ex)
                {
                    SetBusy(PsuBusyKey, $"The power supply ({ex.Device}) is open in another program");
                    _psu?.Dispose();
                    _psu = null;
                }
                catch (Exception ex)
                {
                    LogError($"PSU connect failed", ex);
                    _psu?.Dispose();
                    _psu = null;
                }
            }

            ConnectControllers();
        }
    }

    /// <summary>Configure iCUE LINK Adapters from settings (all of them, or only the listed serials).</summary>
    private void ApplyAdapters(ILinkHub hub, HashSet<string>? only)
    {
        foreach (var d in hub.Devices.Where(d => d.Model.Kind == LinkKind.Adapter).ToList())
        {
            if (only is not null && !only.Contains(d.Serial)) continue;
            int id = _adapters.GetValueOrDefault(d.Serial, 0);
            // On connect, leave unconfigured adapters alone (whatever iCUE set stays); explicit changes are applied.
            if (only is null && id == 0) continue;
            if (LinkAdapterCatalog.Find(id) is not { } accessory) continue;
            try
            {
                hub.ConfigureAdapter(d.Channel, accessory);
                _lightingDirty = true;
            }
            catch (Exception ex) { LogError($"Adapter on channel {d.Channel}: configuration failed", ex); }
        }
    }

    private void ConnectMemory()
    {
        if (_memoryScanned || !_rgbMemory) return;
        // Needs the SMBus that LibreHardwareMonitor opens over PawnIO; wait until the sensors have been read once.
        if (!_demo && (!_pawnIo || _sensors is not LhmSensors || Latest is null)) return;
        _memoryScanned = true;
        try
        {
            IEnumerable<ISmBus> buses = _demo ? [new SimulatedSmBus()] : RamSpdBus.Registered();
            foreach (var bus in buses)
            {
                var modules = CorsairMemory.Detect(bus, Log);
                if (modules.Count == 0) continue;
                var memory = new CorsairMemory(bus, modules);
                memory.BlockWritesUnsupported += code => Log($"Memory SMBus has no block writes (0x{code:X8}); using word writes");
                AddController(MemoryKey, memory);
                return;   // one memory bus is enough; modules sit on the first one
            }
        }
        catch (Exception ex) { LogError("RGB memory detection failed", ex); }
    }

    private void ConnectControllers()
    {
        ConnectMemory();
        if (_demo)
        {
            if (!_controllers.ContainsKey("demo")) AddController("demo", new SimulatedController());
            return;
        }
        IEnumerable<(HidSharp.HidDevice Device, ControllerModel Model, string Serial)> found;
        try { found = DeviceScanner.FindControllers().ToList(); }
        catch (Exception ex) { LogError($"Controller scan failed", ex); return; }

        // Forget "in use" notes for controllers that are no longer there.
        var present = found.Select(f => $"ctrl:{f.Model.Pid:X4}:{f.Serial}").ToHashSet();
        foreach (var gone in _busy.Keys.Where(k => k.StartsWith("ctrl:") && !present.Contains(k)).ToList()) _busy.Remove(gone);

        foreach (var (device, model, serial) in found)
        {
            string key = $"{model.Pid:X4}:{serial}";
            if (_controllers.ContainsKey(key)) continue;
            ICoolingController? c = null;
            try
            {
                c = ControllerFactory.Create(device, model, serial, id => _ledCounts.TryGetValue(id, out var n) ? n : null, _coreLighting);
                c.Open();
                AddController(key, c);
                ClearBusy("ctrl:" + key);
            }
            catch (DeviceInUseException)
            {
                SetBusy("ctrl:" + key, $"The {model.Name} is open in another program");
                try { c?.Dispose(); } catch { }
            }
            catch (Exception ex)
            {
                LogError($"{model.Name} connect failed", ex);
                try { c?.Dispose(); } catch { }
            }
        }
    }

    private void AddController(string key, ICoolingController c)
    {
        _controllers[key] = new ControllerSlot(c);
        _lightingDirty = true;
        var parts = new List<string>();
        int speed = c.Channels.Count(x => x.HasSpeed), ports = c.Channels.Count(x => x.Kind == LinkKind.LedStrip),
            mem = c.Channels.Count(x => x.Kind == LinkKind.Memory);
        if (speed > 0) parts.Add($"{speed} fan{(speed == 1 ? "" : "s")}/pumps");
        if (ports > 0) parts.Add($"{ports} RGB port{(ports == 1 ? "" : "s")}");
        if (mem > 0) parts.Add($"{mem} module{(mem == 1 ? "" : "s")}");
        if (c.Probes.Count > 0) parts.Add($"{c.Probes.Count} temp probe{(c.Probes.Count == 1 ? "" : "s")}");
        Log($"Connected: {c.Name}, firmware {c.Firmware} ({string.Join(", ", parts)})");
    }

    private void DisconnectController(string key)
    {
        if (!_controllers.Remove(key, out var slot)) return;
        try { slot.C.Close(); } catch { }
        try { slot.C.Dispose(); } catch { }
    }

    private void Tick()
    {
        var profile = Volatile.Read(ref _profile);
        ISystemSensors? sensors;
        ILinkHub? hub;
        IPsu? psu;
        lock (_deviceLock) { sensors = _sensors; hub = _hub; psu = _psu; }

        try { sensors?.Update(); } catch (Exception ex) { LogError($"Sensor read failed", ex); }

        if (psu is not null)
        {
            try { _psuStatus = psu.ReadStatus(); }
            catch (Exception ex)
            {
                LogError($"PSU read failed", ex);
                _psuStatus = null;
                lock (_deviceLock) { _psu?.Dispose(); _psu = null; }
                psu = null;
            }
        }

        if (hub is not null)
        {
            try
            {
                foreach (var r in hub.ReadSensors()) _readings[r.Channel] = r;
            }
            catch (Exception ex)
            {
                LogError($"Hub read failed, reconnecting", ex);
                lock (_deviceLock) DisconnectHub();
                hub = null;
            }
        }

        List<KeyValuePair<string, ControllerSlot>> controllers;
        lock (_deviceLock) controllers = _controllers.ToList();
        foreach (var (key, slot) in controllers)
        {
            try { slot.Status = slot.C.Read(); }
            catch (Exception ex)
            {
                LogError($"{slot.C.Name} read failed, reconnecting", ex);
                lock (_deviceLock) DisconnectController(key);
            }
        }
        lock (_deviceLock) controllers = _controllers.ToList();
        // Device temperatures usable as curve sources ("Custom sensor"): LINK devices with a sensor (QX fans,
        // AIO / pump coolant, CPU blocks) and controller probes. Ids are stable per device serial.
        var linkTemps = hub?.Devices
            .Select(d => (d, t: _readings.GetValueOrDefault(d.Channel)?.TempC))
            .Where(x => x.t is not null)
            .Select(x => new SensorValue($"link:{x.d.Serial}",
                $"{x.d.Name.Replace("iCUE LINK ", "")}{(x.d.Model.IsPump ? " coolant" : "")} (ch {x.d.Channel})", "iCUE LINK", x.t!.Value))
            ?? [];
        _probeTemps = linkTemps
            .Concat(controllers
                .SelectMany(kv => kv.Value.C.Probes
                    .Where(p => kv.Value.Status?.Temps.ContainsKey(p.Id) == true)
                    .Select(p => new SensorValue(p.Id, p.Name, kv.Value.C.Name, kv.Value.Status!.Temps[p.Id]))))
            .ToList();

        // LINK coolant first; otherwise the liquid sensor of a Commander CORE AIO.
        double? coolant = CoolantTemp(hub) ?? controllers.Select(kv => kv.Value.Status?.CoolantC).FirstOrDefault(c => c is not null);
        var failReasons = new List<string>();

        // Critical coolant with 5 °C hysteresis.
        if (coolant is { } c)
        {
            if (!_critical && c >= _criticalC) { _critical = true; Log($"CRITICAL coolant {c:0.0}°C - all cooling to 100%"); }
            else if (_critical && c < _criticalC - 5) { _critical = false; Log("Coolant back to normal"); }
        }
        if (_critical) failReasons.Add($"Coolant ≥ {_criticalC:0}°C");

        if (hub is not null)
        {
            var duties = new Dictionary<byte, byte>();
            foreach (var d in hub.Devices)
            {
                int target = TargetDuty(profile, d.Serial, d.Model.IsPump, $"{d.Name} ch{d.Channel}", sensors, coolant, failReasons);
                int prev = _duty.TryGetValue(d.Channel, out var p) ? p : target;
                int next = LinkProtocol.ClampDuty(d.Model, Ramp(prev, target));
                _duty[d.Channel] = next;
                duties[d.Channel] = (byte)next;
            }

            if (DateTime.UtcNow - _lastDutyWrite > TimeSpan.FromSeconds(1))
            {
                try
                {
                    hub.SetDuties(duties);
                    _lastDutyWrite = DateTime.UtcNow;
                }
                catch (Exception ex)
                {
                    LogError($"Hub speed write failed", ex);
                    lock (_deviceLock) DisconnectHub();
                    hub = null;
                }
            }
        }

        foreach (var (key, slot) in controllers)
        {
            var duties = new Dictionary<string, int>();
            foreach (var ch in slot.C.Channels.Where(c => c.HasSpeed))
            {
                int target = TargetDuty(profile, ch.Id, ch.IsPump, $"{slot.C.Name} {ch.Name}", sensors, coolant, failReasons);
                int prev = slot.Duty.TryGetValue(ch.Id, out var p) ? p : target;
                int next = Math.Clamp(Ramp(prev, target), ch.MinDuty, 100);
                slot.Duty[ch.Id] = next;
                duties[ch.Id] = next;
            }
            if (duties.Count == 0) continue;
            try { slot.C.SetDuties(duties); }
            catch (Exception ex)
            {
                LogError($"{slot.C.Name} speed write failed, reconnecting", ex);
                lock (_deviceLock) DisconnectController(key);
            }
        }

        if (psu is not null) ApplyPsuFan(psu, profile, sensors, coolant, failReasons);

        Publish(profile, sensors, hub, coolant, failReasons);
    }

    /// <summary>Profile target for one fan or pump, with the critical-coolant and missing-sensor fail-safes.</summary>
    private int TargetDuty(Profile profile, string id, bool isPump, string label, ISystemSensors? sensors, double? coolant, List<string> fail)
    {
        var settings = profile.CoolingFor(id, isPump);
        if (_critical || settings.Mode == CoolingMode.Max) return 100;
        if (settings.Mode == CoolingMode.Fixed) return settings.FixedDuty;
        var t = Resolve(settings.Source, settings.CustomSensorId, sensors, coolant);
        if (t is null)
        {
            fail.Add($"{label}: sensor {settings.Source} missing");
            return 100;
        }
        return settings.Evaluate(t.Value);
    }

    /// <summary>Up immediately, down at most 4%/s to avoid hunting.</summary>
    private static int Ramp(int prev, int target) => target >= prev ? target : Math.Max(target, prev - 4);

    private void ApplyPsuFan(IPsu psu, Profile profile, ISystemSensors? sensors, double? coolant, List<string> fail)
    {
        try
        {
            var s = profile.Psu;
            switch (s.FanMode)
            {
                case PsuFanMode.Hardware:
                    if (_psuStatus?.FanSoftwareMode == true) psu.SetFanHardwareMode();
                    break;
                case PsuFanMode.Fixed:
                    psu.SetFanDuty(s.FixedDuty);
                    break;
                case PsuFanMode.Curve:
                    var t = Resolve(s.Curve.Source, s.Curve.CustomSensorId, sensors, coolant);
                    if (t is null) { fail.Add("PSU fan sensor missing"); psu.SetFanHardwareMode(); }
                    else psu.SetFanDuty(s.Curve.Evaluate(t.Value));
                    break;
            }
        }
        catch (Exception ex) { LogError($"PSU fan write failed", ex); }
    }

    private double? CoolantTemp(ILinkHub? hub)
    {
        if (hub is null) return null;
        // Prefer AIO / pump coolant sensors, then any other LINK temperature probe.
        var withTemp = hub.Devices
            .Select(d => (d, r: _readings.GetValueOrDefault(d.Channel)))
            .Where(x => x.r?.TempC is not null)
            .ToList();
        var pump = withTemp.FirstOrDefault(x => x.d.Model.IsPump);
        if (pump.r is not null) return pump.r.TempC;
        var block = withTemp.FirstOrDefault(x => x.d.Model.Kind == LinkKind.CpuBlock);
        if (block.r is not null) return block.r.TempC;
        return withTemp.Count > 0 ? withTemp.Max(x => x.r!.TempC) : null;
    }

    private double? Resolve(SensorSource src, string? customId, ISystemSensors? s, double? coolant) => src switch
    {
        SensorSource.Coolant => coolant,
        SensorSource.Cpu => s?.CpuTemp,
        SensorSource.Gpu => s?.GpuTemp,
        SensorSource.CpuGpuMax => (s?.CpuTemp, s?.GpuTemp) switch
        {
            (null, null) => null,
            var (a, b) => Math.Max(a ?? double.MinValue, b ?? double.MinValue),
        },
        SensorSource.PsuTemp => _psuStatus?.CaseTempC,
        SensorSource.Custom => (s?.Temperatures ?? []).Concat(_probeTemps).FirstOrDefault(t => t.Id == customId)?.Value,
        _ => null,
    };

    private Dictionary<string, string> _names = [];

    private string NameFor(string key, string fallback) =>
        Volatile.Read(ref _names).TryGetValue(key, out var n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : fallback;

    private IReadOnlyList<string> BusySnapshot()
    {
        lock (_deviceLock) return _busy.Values.ToList();
    }

    private void Publish(Profile profile, ISystemSensors? sensors, ILinkHub? hub, double? coolant, List<string> fail)
    {
        var colors = Volatile.Read(ref _colors);
        var devices = hub?.Devices.Select(d =>
        {
            var r = _readings.GetValueOrDefault(d.Channel);
            return new DeviceState(d.Channel, d.Serial, NameFor(d.Serial, d.Name), d.Model.Kind, d.LedCount, r?.Rpm, r?.TempC,
                _duty.GetValueOrDefault(d.Channel), colors.GetValueOrDefault(d.Channel) ?? [],
                d.Model.HasTemp || r?.TempC is not null, ModelName: d.Name);
        }).ToList() ?? [];

        List<ControllerSlot> slots;
        lock (_deviceLock) slots = _controllers.Values.ToList();
        foreach (var slot in slots)
            foreach (var ch in slot.C.Channels)
            {
                int? rpm = slot.Status?.Rpm.TryGetValue(ch.Id, out var r) == true ? r : null;
                devices.Add(new DeviceState((byte)ch.Index, ch.Id, NameFor(ch.Id, ch.Name), ch.Kind, ch.LedCount, rpm, null,
                    slot.Duty.GetValueOrDefault(ch.Id), slot.Colors.GetValueOrDefault(ch.Id) ?? [], false, slot.C.Name, ch.Name));
            }
        var controllerInfo = slots.Select(s => new ControllerInfo(s.C.Name, s.C.Firmware, s.C.Serial,
            s.C.Channels.Count, s.C.Probes.Count)).ToList();

        var snap = new EngineSnapshot(DateTime.Now,
            hub is not null, hub?.Name ?? "No LINK hub found", hub?.Firmware ?? "",
            devices, _psu is null ? null : NameFor(AppSettings.PsuNameKey, _psuName ?? "Power supply"), _psuStatus,
            sensors?.CpuTemp, sensors?.GpuTemp, sensors?.CpuLoad, sensors?.GpuLoad, coolant,
            [.. _probeTemps, .. sensors?.Temperatures ?? []],
            fail.Count > 0, fail.Count > 0 ? string.Join("; ", fail.Distinct()) : null,
            profile.Name,
            sensors?.Cpu, sensors?.Gpu, sensors?.Memory, sensors?.Hardware ?? [],
            _pawnIo, controllerInfo, _psu is null ? null : _psuName, _conflicts,
            BusySnapshot(), _hubControlledElsewhere && hub is null);
        Latest = snap;
        Updated?.Invoke(snap);
    }

    // ---------------------------------------------------------------- lighting

    private void LightingLoop()
    {
        var ct = _cts.Token;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        byte[]? lastFrame = null;
        DateTime lastWrite = DateTime.MinValue;

        while (!ct.IsCancellationRequested)
        {
            var frameStart = clock.Elapsed;
            bool dirty = _lightingDirty;
            ILinkHub? hub;
            lock (_deviceLock) hub = _hub;

            if (hub is not null)
            {
                try
                {
                    var profile = Volatile.Read(ref _profile);
                    var frame = RenderFrame(hub, profile, clock.Elapsed.TotalSeconds);
                    bool changed = lastFrame is null || !frame.AsSpan().SequenceEqual(lastFrame) || _lightingDirty;
                    // Static scenes are refreshed every 5 s in case the hub drops them.
                    if (changed || DateTime.UtcNow - lastWrite > TimeSpan.FromSeconds(5))
                    {
                        hub.WriteColors(frame);
                        lastFrame = frame;
                        lastWrite = DateTime.UtcNow;
                        _lightingDirty = false;
                    }
                }
                catch (Exception ex)
                {
                    LogError($"Lighting write failed", ex);
                    lastFrame = null;
                    ct.WaitHandle.WaitOne(1000);
                }
            }
            else lastFrame = null;

            LightControllers(clock.Elapsed.TotalSeconds, dirty, ct);
            if (dirty && hub is null) _lightingDirty = false;

            var wait = TimeSpan.FromMilliseconds(33) - (clock.Elapsed - frameStart);
            if (wait > TimeSpan.Zero) ct.WaitHandle.WaitOne(wait);
        }
    }

    private void LightControllers(double t, bool dirty, CancellationToken ct)
    {
        List<KeyValuePair<string, ControllerSlot>> slots;
        lock (_deviceLock) slots = _controllers.Where(kv => kv.Value.C.SupportsLighting).ToList();
        foreach (var (_, slot) in slots)
        {
            try
            {
                var profile = Volatile.Read(ref _profile);
                var ports = slot.C.Channels.Where(c => c.LedCount > 0).ToList();
                int total = ports.Sum(c => c.LedCount), offset = 0;
                var colors = new Dictionary<string, Rgb[]>();
                var frame = new byte[total * 3];
                for (int i = 0; i < ports.Count; i++)
                {
                    var ch = ports[i];
                    var s = profile.LightingFor(ch.Id);
                    var leds = new Rgb[ch.LedCount];
                    EffectRenderer.Render(s, t, new LedContext(i, offset, total), LightingTemp(s), leds);
                    double scale = Math.Clamp(s.Brightness, 0, 100) / 100.0;
                    for (int j = 0; j < leds.Length; j++)
                    {
                        leds[j] = leds[j].Scale(scale);
                        int o = (offset + j) * 3;
                        (frame[o], frame[o + 1], frame[o + 2]) = (leds[j].R, leds[j].G, leds[j].B);
                    }
                    colors[ch.Id] = leds;
                    offset += ch.LedCount;
                }
                slot.Colors = colors;
                // Software lighting needs a refresh every few seconds even when nothing changes.
                bool changed = slot.LastFrame is null || dirty || !frame.AsSpan().SequenceEqual(slot.LastFrame);
                if (changed || DateTime.UtcNow - slot.LastWrite > TimeSpan.FromSeconds(3))
                {
                    slot.C.WriteColors(colors);
                    slot.LastFrame = frame;
                    slot.LastWrite = DateTime.UtcNow;
                }
            }
            catch (Exception ex)
            {
                LogError($"{slot.C.Name} lighting write failed", ex);
                slot.LastFrame = null;
                ct.WaitHandle.WaitOne(1000);
            }
        }
    }

    private double? LightingTemp(LightingSettings s) => s.Source switch
    {
        SensorSource.Coolant => Latest?.CoolantTemp,
        SensorSource.Cpu => Latest?.CpuTemp,
        SensorSource.Gpu => Latest?.GpuTemp,
        SensorSource.CpuGpuMax => Math.Max(Latest?.CpuTemp ?? 0, Latest?.GpuTemp ?? 0),
        SensorSource.PsuTemp => Latest?.Psu?.CaseTempC,
        SensorSource.Custom => Latest?.Temperatures.FirstOrDefault(x => x.Id == s.CustomSensorId)?.Value,
        _ => null,
    };

    private byte[] RenderFrame(ILinkHub hub, Profile profile, double t)
    {
        int total = hub.Devices.Sum(d => d.LedCount);
        double portLimit = LinkProtocol.PortBrightnessLimit(total);
        var frame = new byte[total * 3];
        var colors = new Dictionary<byte, Rgb[]>();
        int offset = 0, index = 0;

        foreach (var d in hub.Devices.OrderBy(d => d.Channel))
        {
            if (d.LedCount == 0) continue;
            var s = profile.LightingFor(d.Serial);
            var leds = new Rgb[d.LedCount];
            EffectRenderer.Render(s, t, new LedContext(index, offset, total), LightingTemp(s), leds);

            double scale = Math.Clamp(s.Brightness, 0, 100) / 100.0 * portLimit;
            for (int i = 0; i < leds.Length; i++)
            {
                var c = leds[i].Scale(scale);
                leds[i] = c;
                int o = (offset + i) * 3;
                frame[o] = c.R;
                frame[o + 1] = c.G;
                frame[o + 2] = c.B;
            }
            colors[d.Channel] = leds;
            offset += d.LedCount;
            index++;
        }
        Volatile.Write(ref _colors, colors);
        return frame;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>A hub that failed to open: close its USB handle (it was never stored in <c>_hub</c>).</summary>
    private void CloseFailedHub(ILinkHub? hub)
    {
        if (hub is not null && !ReferenceEquals(hub, _hub)) { try { hub.Dispose(); } catch { } }
        DisconnectHub();
    }

    private void DisconnectHub()
    {
        if (_hub is null) return;
        try { _hub.Dispose(); } catch { }
        _hub = null;
        MarkHub(false);
        _readings.Clear();
    }

    private void Log(string msg)
    {
        AppLog.Info(msg);
        Show(msg);
    }

    /// <summary>Short message in the on-screen log; full exception with stack trace in the log file.</summary>
    private void LogError(string msg, Exception ex)
    {
        AppLog.Error(msg, ex);
        Show($"{msg}: {ex.Message}");
    }

    private void Show(string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {msg}";
        _log.Enqueue(line);
        while (_log.Count > MaxLog && _log.TryDequeue(out _)) { }
        Logged?.Invoke(line);
    }

    private sealed class NullSensors : ISystemSensors
    {
        public void Update() { }
        public IReadOnlyList<SensorValue> Temperatures => [];
        public double? CpuTemp => null;
        public double? GpuTemp => null;
        public double? CpuLoad => null;
        public double? GpuLoad => null;
        public CpuDetails? Cpu => null;
        public GpuDetails? Gpu => null;
        public MemoryDetails? Memory => null;
        public IReadOnlyList<HardwareInfo> Hardware => [];
        public void Dispose() { }
    }
}

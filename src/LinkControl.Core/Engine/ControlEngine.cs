using System.Collections.Concurrent;
using LinkControl.Core.Devices;
using LinkControl.Core.Devices.Link;
using LinkControl.Core.Devices.Psu;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;
using LinkControl.Core.Profiles;
using LinkControl.Core.Sensors;

namespace LinkControl.Core.Engine;

public sealed record DeviceState(
    byte Channel, string Serial, string Name, LinkKind Kind, int LedCount,
    int? Rpm, double? TempC, int Duty, Rgb[] Colors, bool HasTempSensor);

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
    bool PawnIoInstalled);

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

    public ControlEngine(Profile profile, AppSettings settings, bool? demo = null)
    {
        _profile = profile.Clone();
        _demo = demo ?? settings.DemoMode;
        _criticalC = settings.CriticalCoolantC;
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

    public void ApplySettings(AppSettings s) => _criticalC = s.CriticalCoolantC;

    /// <summary>Re-open the hardware sensors, e.g. after the PawnIO driver was installed.</summary>
    public void ReloadSensors()
    {
        lock (_deviceLock)
        {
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
        DateTime nextConnect = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try
            {
                if (DateTime.UtcNow >= nextConnect)
                {
                    EnsureConnected();
                    nextConnect = DateTime.UtcNow.AddSeconds(5);
                }
                Tick();
            }
            catch (Exception ex)
            {
                Log($"Cooling loop error: {ex.Message}");
            }
            var wait = TimeSpan.FromSeconds(1) - (DateTime.UtcNow - started);
            if (wait > TimeSpan.Zero) ct.WaitHandle.WaitOne(wait);
        }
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
                catch (Exception ex) { Log($"System sensors unavailable: {ex.Message}"); _sensors = new NullSensors(); }
            }

            if (_hub is null)
            {
                try
                {
                    ILinkHub? hub = null;
                    if (_demo) hub = new SimulatedLinkHub();
                    else if (DeviceScanner.FindLinkHub() is { } dev) hub = new LinkHub(HidSharpTransport.Open(dev), Log);
                    if (hub is not null)
                    {
                        hub.Open();
                        _hub = hub;
                        _duty.Clear();
                        _lastDutyWrite = DateTime.MinValue;
                        _lightingDirty = true;
                        Log($"Connected: {hub.Name} ({hub.Devices.Count} devices)");
                        // Black frame first; QX+RX chains misbehave without the gap.
                        hub.WriteColors(new byte[hub.Devices.Sum(d => d.LedCount) * 3]);
                        Thread.Sleep(40);
                    }
                }
                catch (Exception ex)
                {
                    Log($"LINK hub connect failed: {ex.Message}");
                    DisconnectHub();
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
                    if (psu is not null)
                    {
                        psu.Initialize();
                        _psu = psu;
                        _psuName = psu.Name;
                        Log($"Connected: {psu.Name}");
                    }
                }
                catch (Exception ex)
                {
                    Log($"PSU connect failed: {ex.Message}");
                    _psu?.Dispose();
                    _psu = null;
                }
            }
        }
    }

    private void Tick()
    {
        var profile = Volatile.Read(ref _profile);
        ISystemSensors? sensors;
        ILinkHub? hub;
        IPsu? psu;
        lock (_deviceLock) { sensors = _sensors; hub = _hub; psu = _psu; }

        try { sensors?.Update(); } catch (Exception ex) { Log($"Sensor read failed: {ex.Message}"); }

        if (psu is not null)
        {
            try { _psuStatus = psu.ReadStatus(); }
            catch (Exception ex)
            {
                Log($"PSU read failed: {ex.Message}");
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
                Log($"Hub read failed, reconnecting: {ex.Message}");
                lock (_deviceLock) DisconnectHub();
                hub = null;
            }
        }

        double? coolant = CoolantTemp(hub);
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
                var settings = profile.CoolingFor(d.Serial, d.Model.IsPump);
                int target;
                if (_critical || settings.Mode == CoolingMode.Max) target = 100;
                else if (settings.Mode == CoolingMode.Fixed) target = settings.FixedDuty;
                else
                {
                    var t = Resolve(settings.Source, settings.CustomSensorId, sensors, coolant);
                    if (t is null)
                    {
                        target = 100;
                        failReasons.Add($"{d.Name} ch{d.Channel}: sensor {settings.Source} missing");
                    }
                    else target = settings.Evaluate(t.Value);
                }

                // Ramp: up immediately, down at most 4%/s to avoid hunting.
                int prev = _duty.TryGetValue(d.Channel, out var p) ? p : target;
                int next = target >= prev ? target : Math.Max(target, prev - 4);
                next = LinkProtocol.ClampDuty(d.Model, next);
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
                    Log($"Hub speed write failed: {ex.Message}");
                    lock (_deviceLock) DisconnectHub();
                    hub = null;
                }
            }
        }

        if (psu is not null) ApplyPsuFan(psu, profile, sensors, coolant, failReasons);

        Publish(profile, sensors, hub, coolant, failReasons);
    }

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
        catch (Exception ex) { Log($"PSU fan write failed: {ex.Message}"); }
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
        SensorSource.Custom => s?.Temperatures.FirstOrDefault(t => t.Id == customId)?.Value,
        _ => null,
    };

    private void Publish(Profile profile, ISystemSensors? sensors, ILinkHub? hub, double? coolant, List<string> fail)
    {
        var colors = Volatile.Read(ref _colors);
        var devices = hub?.Devices.Select(d =>
        {
            var r = _readings.GetValueOrDefault(d.Channel);
            return new DeviceState(d.Channel, d.Serial, d.Name, d.Model.Kind, d.LedCount, r?.Rpm, r?.TempC,
                _duty.GetValueOrDefault(d.Channel), colors.GetValueOrDefault(d.Channel) ?? [],
                d.Model.HasTemp || r?.TempC is not null);
        }).ToList() ?? [];

        var snap = new EngineSnapshot(DateTime.Now,
            hub is not null, hub?.Name ?? "No LINK hub found", hub?.Firmware ?? "",
            devices, _psu is null ? null : _psuName, _psuStatus,
            sensors?.CpuTemp, sensors?.GpuTemp, sensors?.CpuLoad, sensors?.GpuLoad, coolant,
            sensors?.Temperatures ?? [],
            fail.Count > 0, fail.Count > 0 ? string.Join("; ", fail.Distinct()) : null,
            profile.Name,
            sensors?.Cpu, sensors?.Gpu, sensors?.Memory, sensors?.Hardware ?? [],
            _pawnIo);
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
                    Log($"Lighting write failed: {ex.Message}");
                    lastFrame = null;
                    ct.WaitHandle.WaitOne(1000);
                }
            }
            else lastFrame = null;

            var wait = TimeSpan.FromMilliseconds(33) - (clock.Elapsed - frameStart);
            if (wait > TimeSpan.Zero) ct.WaitHandle.WaitOne(wait);
        }
    }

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
            double? temp = s.Source switch
            {
                SensorSource.Coolant => Latest?.CoolantTemp,
                SensorSource.Cpu => Latest?.CpuTemp,
                SensorSource.Gpu => Latest?.GpuTemp,
                SensorSource.CpuGpuMax => Math.Max(Latest?.CpuTemp ?? 0, Latest?.GpuTemp ?? 0),
                SensorSource.PsuTemp => Latest?.Psu?.CaseTempC,
                SensorSource.Custom => Latest?.Temperatures.FirstOrDefault(x => x.Id == s.CustomSensorId)?.Value,
                _ => null,
            };
            EffectRenderer.Render(s, t, new LedContext(index, offset, total), temp, leds);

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

    private void DisconnectHub()
    {
        if (_hub is null) return;
        try { _hub.Dispose(); } catch { }
        _hub = null;
        _readings.Clear();
    }

    private void Log(string msg)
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

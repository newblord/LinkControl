using LinkControl.Core.Devices.Controllers;
using LinkControl.Core.Devices.Link;
using LinkControl.Core.Devices.Psu;
using LinkControl.Core.Hid;

// linkctl: hardware diagnostics without the GUI.
//   scan     list Corsair HID interfaces (read-only, safe while iCUE runs)
//   psu      read PSU status (read-only PMBus queries)
//   hub      take the LINK hub into software mode, list devices + sensors, return it to hardware mode
//   fans N   hub: set every fan/pump to N% for 10 s, then hand back to hardware mode
//   controllers  Commander PRO / CORE / CORE XT / ST / DUO, Lighting Node and Hydro AIOs: channels, rpm, probes (read-only)

var cmd = args.FirstOrDefault() ?? "scan";
try
{
    switch (cmd)
    {
        case "scan":
            foreach (var line in DeviceScanner.DescribeAll()) Console.WriteLine(line);
            Console.WriteLine();
            Console.WriteLine($"LINK hub control interface: {(DeviceScanner.FindLinkHub() is { } h ? h.DevicePath : "not found")}");
            foreach (var (d, m) in DeviceScanner.FindPsus()) Console.WriteLine($"PSU: {m.Name} at {d.DevicePath}");
            foreach (var (d, m, sn) in DeviceScanner.FindControllers()) Console.WriteLine($"Controller: {m.Name} (serial {sn}) at {d.DevicePath}");
            break;

        case "controllers":
        {
            // Read-only: lists channels and readings; nothing is changed, so the device keeps its own settings.
            var found = DeviceScanner.FindControllers().ToList();
            if (found.Count == 0) Console.WriteLine("No Commander, Lighting Node or Hydro AIO found.");
            foreach (var (dev, model, serial) in found)
            {
                using var c = ControllerFactory.Create(dev, model, serial);
                c.Open();
                Console.WriteLine($"{c.Name}  firmware {c.Firmware}  serial {c.Serial}");
                var s = c.Read();
                foreach (var ch in c.Channels)
                    Console.WriteLine($"  {ch.Name,-16} {ch.Kind,-9} " +
                        (ch.HasSpeed ? $"{s.Rpm.GetValueOrDefault(ch.Id),6} rpm" : $"{ch.LedCount} LEDs (assumed)") + $"   id {ch.Id}");
                foreach (var p in c.Probes)
                    Console.WriteLine($"  {p.Name,-16} {(s.Temps.TryGetValue(p.Id, out var t) ? $"{t:0.0} °C" : "–")}   id {p.Id}");
                Console.WriteLine();
            }
            break;
        }

        case "sensors":
        {
            var computer = new LibreHardwareMonitor.Hardware.Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMotherboardEnabled = true };
            computer.Open();
            foreach (var hw in computer.Hardware)
            {
                hw.Update();
                Console.WriteLine($"{hw.HardwareType}: {hw.Name}");
                foreach (var s in hw.Sensors.Where(s => s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Temperature))
                    Console.WriteLine($"   {s.Name,-28} {s.Value?.ToString("0.0") ?? "null"}");
                foreach (var sub in hw.SubHardware)
                {
                    sub.Update();
                    foreach (var s in sub.Sensors.Where(s => s.SensorType == LibreHardwareMonitor.Hardware.SensorType.Temperature))
                        Console.WriteLine($"   [{sub.Name}] {s.Name,-20} {s.Value?.ToString("0.0") ?? "null"}");
                }
            }
            computer.Close();
            break;
        }

        case "psu":
        {
            var (dev, model) = DeviceScanner.FindPsus().FirstOrDefault();
            if (dev is null) { Console.WriteLine("No supported PSU found."); return 1; }
            using var psu = new HxiPsu(HidSharpTransport.Open(dev), model);
            psu.Initialize();
            var s = psu.ReadStatus();
            Console.WriteLine(psu.Name);
            Console.WriteLine($"  Input        {s.InputVolts:0.0} V   {s.InputWatts?.ToString("0") ?? "?"} W   efficiency {s.EfficiencyPercent?.ToString("0") ?? "?"}%");
            Console.WriteLine($"  Output       {s.OutputWatts:0.0} W");
            foreach (var r in s.Rails) Console.WriteLine($"  {r.Name,-6}       {r.Volts:0.00} V  {r.Amps:0.00} A  {r.Watts:0.0} W");
            Console.WriteLine($"  Temps        VRM {s.VrmTempC:0.0}°C   case {s.CaseTempC:0.0}°C");
            Console.WriteLine($"  Fan          {s.FanRpm:0} rpm   mode {(s.FanSoftwareMode ? "software" : "hardware")}");
            Console.WriteLine($"  +12V OCP     {(s.MultiRailOcp ? "multi-rail" : "single-rail")}");
            Console.WriteLine($"  Uptime       {s.Uptime}   total {s.TotalUptime.TotalHours:0} h");
            break;
        }

        case "hub":
        case "fans":
        {
            var dev = DeviceScanner.FindLinkHub();
            if (dev is null) { Console.WriteLine("No iCUE LINK System Hub found."); return 1; }
            using var hub = new LinkHub(HidSharpTransport.Open(dev), Console.WriteLine);
            hub.Open();
            try
            {
                if (cmd == "fans")
                {
                    int pct = int.Parse(args.ElementAtOrDefault(1) ?? "50");
                    var duties = hub.Devices.ToDictionary(d => d.Channel, d => LinkProtocol.ClampDuty(d.Model, pct));
                    hub.SetDuties(duties);
                    Console.WriteLine($"Set {duties.Count} channels to ~{pct}% (pump minimums enforced). Watching for 10 s...");
                    for (int i = 0; i < 10; i++) { Thread.Sleep(1000); Print(hub); }
                }
                else Print(hub);
            }
            finally { hub.Close(); }
            break;
        }

        default:
            Console.WriteLine("usage: linkctl [scan | psu | hub | fans <percent>]");
            return 1;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    Console.Error.WriteLine("If iCUE is running it may be holding the device; quit iCUE and stop the Corsair services first.");
    return 2;
}

static void Print(ILinkHub hub)
{
    var readings = hub.ReadSensors().ToDictionary(r => r.Channel);
    foreach (var d in hub.Devices)
    {
        var r = readings.GetValueOrDefault(d.Channel);
        Console.WriteLine($"  ch{d.Channel,2} {d.Name,-24} {r?.Rpm?.ToString() ?? "-",6} rpm  {r?.TempC?.ToString("0.0") ?? "-",5} °C  leds {d.LedCount}");
    }
}

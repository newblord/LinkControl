using HidSharp;
using LinkControl.Core.Devices.Controllers;
using LinkControl.Core.Devices.Psu;

namespace LinkControl.Core.Hid;

public static class DeviceScanner
{
    public const int CorsairVid = 0x1B1C;
    public const int LinkHubPid = 0x0C3F;
    public const int LinkHubReportLength = 513;

    public static HidDevice? FindLinkHub()
    {
        var candidates = DeviceList.Local.GetHidDevices(CorsairVid, LinkHubPid).ToList();
        // The hub exposes two HID interfaces; the control interface is MI_00 with 512-byte reports.
        return candidates.FirstOrDefault(d => SafeOutLen(d) == LinkHubReportLength && d.DevicePath.Contains("mi_00", StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(d => SafeOutLen(d) == LinkHubReportLength);
    }

    public static IEnumerable<(HidDevice Device, PsuModel Model)> FindPsus()
    {
        foreach (var d in DeviceList.Local.GetHidDevices(CorsairVid))
        {
            var model = PsuCatalog.Find(d.ProductID);
            if (model is null) continue;
            if (SafeOutLen(d) != 65) continue;
            yield return (d, model);
        }
    }

    /// <summary>
    /// Commander PRO / CORE family and Lighting Node controllers, one entry per physical device
    /// (the vendor interface with output reports, MI_00 preferred when a device exposes several).
    /// </summary>
    public static IEnumerable<(HidDevice Device, ControllerModel Model, string Serial)> FindControllers()
    {
        var found = DeviceList.Local.GetHidDevices(CorsairVid)
            .Select(d => (Device: d, Model: ControllerCatalog.Find(d.ProductID)))
            .Where(x => x.Model is not null && SafeOutLen(x.Device) >= 64)
            .Select(x => (x.Device, Model: x.Model!, Serial: SafeSerial(x.Device)));
        foreach (var group in found.GroupBy(x => (x.Model.Pid, x.Serial)))
            yield return group.OrderBy(x => x.Device.DevicePath.Contains("mi_00", StringComparison.OrdinalIgnoreCase) ? 0 : 1).First();
    }

    private static string SafeSerial(HidDevice d)
    {
        try
        {
            var s = d.GetSerialNumber();
            if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
        }
        catch { }
        // No serial: derive a stable id from the USB location part of the device path.
        var location = d.DevicePath.Split('#').ElementAtOrDefault(2) ?? d.DevicePath;
        return $"{d.ProductID:X4}-{location.Replace('&', '-').ToUpperInvariant()}";
    }

    public static IEnumerable<string> DescribeAll()
    {
        foreach (var d in DeviceList.Local.GetHidDevices(CorsairVid))
        {
            string name;
            try { name = d.GetProductName(); } catch { name = "?"; }
            yield return $"PID 0x{d.ProductID:X4}  out={SafeOutLen(d)} in={SafeInLen(d)}  {name}  {d.DevicePath}";
        }
    }

    private static int SafeOutLen(HidDevice d) { try { return d.GetMaxOutputReportLength(); } catch { return -1; } }
    private static int SafeInLen(HidDevice d) { try { return d.GetMaxInputReportLength(); } catch { return -1; } }
}

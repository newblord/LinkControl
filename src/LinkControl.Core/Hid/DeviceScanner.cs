using HidSharp;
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

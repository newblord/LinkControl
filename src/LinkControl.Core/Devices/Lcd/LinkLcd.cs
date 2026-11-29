using HidSharp;
using LinkControl.Core.Hid;

namespace LinkControl.Core.Devices.Lcd;

/// <summary>
/// iCUE LINK LCD screens (AIO pump cap 1B1C:0C4E, XD5 ELITE LCD 1B1C:0C43), as documented by OpenLinkHub (lcd.go).
/// A 480x480 JPEG goes out in 1024-byte output reports with report ID 0x02:
/// <c>02 05 01 [last] [chunk index] 00 [LE16 length] [JPEG bytes]</c>, 1016 payload bytes per report.
/// Brightness and rotation are feature reports with report ID 0x03.
/// </summary>
public static class LinkLcdProtocol
{
    public const int Size = 480;
    public const int ReportLength = 1024;
    public const int HeaderLength = 8;
    public const int MaxPayload = ReportLength - HeaderLength;   // 1016

    public static readonly (int Pid, string Name)[] Models = [(0x0C4E, "iCUE LINK AIO LCD"), (0x0C43, "iCUE LINK XD5 LCD")];

    /// <summary>Image reports. The final report is always flagged (OpenLinkHub misses that when the size is an exact multiple of 1016).</summary>
    public static List<byte[]> ImageReports(ReadOnlySpan<byte> jpeg)
    {
        var reports = new List<byte[]>();
        int chunks = Math.Max(1, (jpeg.Length + MaxPayload - 1) / MaxPayload);
        for (int i = 0; i < chunks; i++)
        {
            int start = i * MaxPayload, len = Math.Min(MaxPayload, jpeg.Length - start);
            var r = new byte[ReportLength];
            r[0] = 0x02;
            r[1] = 0x05;
            r[2] = 0x01;
            r[3] = (byte)(i == chunks - 1 ? 0x01 : 0x00);
            r[4] = (byte)i;
            r[6] = (byte)len;
            r[7] = (byte)(len >> 8);
            jpeg.Slice(start, len).CopyTo(r.AsSpan(HeaderLength));
            reports.Add(r);
        }
        return reports;
    }

    public static byte[] Brightness(int percent) => [0x03, 0x0B, (byte)Math.Clamp(percent, 0, 100), 0x01];

    /// <summary>0 = normal, 1 = 90°, 2 = 180°, 3 = 270°.</summary>
    public static byte[] Rotation(int quarterTurns) => [0x03, 0x0C, (byte)(((quarterTurns % 4) + 4) % 4), 0x01];

    /// <summary>Sent when LinkControl stops, so the screen goes back to its own content at full brightness.</summary>
    public static readonly byte[][] Release = [[0x03, 0x1E, 0x01, 0x01], [0x03, 0x1D, 0x00, 0x01], [0x03, 0x0B, 0x64, 0x01]];
}

/// <summary>One connected LCD screen.</summary>
public sealed class LinkLcd : IDisposable
{
    private readonly HidStream _stream;
    private readonly int _featureLength;
    private readonly Lock _lock = new();

    private LinkLcd(HidStream stream, string name, string serial, int featureLength)
    {
        _stream = stream;
        Name = name;
        Serial = serial;
        _featureLength = featureLength;
    }

    public string Name { get; }
    public string Serial { get; }

    /// <summary>Connected LCD screens (interface 0 with 1024-byte output reports).</summary>
    public static IEnumerable<(HidDevice Device, string Name, string Serial)> Find()
    {
        foreach (var (pid, name) in LinkLcdProtocol.Models)
            foreach (var group in DeviceList.Local.GetHidDevices(DeviceScanner.CorsairVid, pid).GroupBy(SafeSerial))
            {
                var dev = group
                    .Where(d => { try { return d.GetMaxOutputReportLength() >= LinkLcdProtocol.ReportLength; } catch { return false; } })
                    .OrderBy(d => d.DevicePath.Contains("mi_00", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault();
                if (dev is not null) yield return (dev, name, group.Key);
            }
    }

    public static LinkLcd Open(HidDevice device, string name, string serial)
    {
        var config = new OpenConfiguration();
        config.SetOption(OpenOption.Exclusive, false);
        var stream = device.Open(config);
        stream.WriteTimeout = 2000;
        int feature;
        try { feature = device.GetMaxFeatureReportLength(); } catch { feature = 0; }
        return new LinkLcd(stream, name, serial, feature);
    }

    public void SendImage(ReadOnlySpan<byte> jpeg)
    {
        var reports = LinkLcdProtocol.ImageReports(jpeg);
        lock (_lock)
            foreach (var r in reports) _stream.Write(r);
    }

    public void SetBrightness(int percent) => Feature(LinkLcdProtocol.Brightness(percent));
    public void SetRotation(int quarterTurns) => Feature(LinkLcdProtocol.Rotation(quarterTurns));

    private void Feature(byte[] report)
    {
        // Feature reports must be sent at the descriptor's full length.
        var buf = new byte[Math.Max(report.Length, _featureLength)];
        report.CopyTo(buf, 0);
        lock (_lock) _stream.SetFeature(buf);
    }

    public void Dispose()
    {
        foreach (var r in LinkLcdProtocol.Release) { try { Feature(r); } catch { } }
        _stream.Dispose();
    }

    private static string SafeSerial(HidDevice d)
    {
        try { return d.GetSerialNumber() ?? d.DevicePath; } catch { return d.DevicePath; }
    }
}

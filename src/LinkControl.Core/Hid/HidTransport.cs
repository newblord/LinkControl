using HidSharp;

namespace LinkControl.Core.Hid;

/// <summary>
/// A HID channel that speaks in "messages": the report without its leading report-ID byte.
/// The devices we talk to use unnumbered reports, so report ID is always 0x00.
/// </summary>
public interface IHidTransport : IDisposable
{
    /// <summary>Message length for writes, excluding the report-ID byte.</summary>
    int OutputLength { get; }
    void Write(ReadOnlySpan<byte> message);
    /// <summary>Blocking read of one input report, report-ID byte stripped.</summary>
    byte[] Read();
    /// <summary>Discard any input reports already queued.</summary>
    void DrainInput();
}

public sealed class HidSharpTransport : IHidTransport
{
    private readonly HidStream _stream;
    private readonly int _outFull;
    private readonly int _inFull;
    private readonly int _timeoutMs;

    private HidSharpTransport(HidStream stream, int outFull, int inFull, int timeoutMs)
    {
        _stream = stream;
        _outFull = outFull;
        _inFull = inFull;
        _timeoutMs = timeoutMs;
        _stream.ReadTimeout = timeoutMs;
        _stream.WriteTimeout = timeoutMs;
    }

    public static HidSharpTransport Open(HidDevice device, int timeoutMs = 1000)
    {
        // Never share hardware with another program: two programs driving one device interleave their commands.
        if (DeviceUse.OpenElsewhere(device.DevicePath))
            throw new DeviceInUseException(SafeName(device));
        var config = new OpenConfiguration();
        config.SetOption(OpenOption.Exclusive, false);
        config.SetOption(OpenOption.Interruptible, true);
        var stream = device.Open(config);
        return new HidSharpTransport(stream, device.GetMaxOutputReportLength(), device.GetMaxInputReportLength(), timeoutMs);
    }

    private static string SafeName(HidDevice device)
    {
        try { return device.GetProductName(); } catch { return $"USB device {device.VendorID:X4}:{device.ProductID:X4}"; }
    }

    public int OutputLength => _outFull - 1;

    public void Write(ReadOnlySpan<byte> message)
    {
        if (message.Length > OutputLength)
            throw new ArgumentException($"Message is {message.Length} bytes, max {OutputLength}.");
        var buf = new byte[_outFull];
        message.CopyTo(buf.AsSpan(1));
        _stream.Write(buf);
    }

    public byte[] Read()
    {
        var buf = new byte[_inFull];
        int n = _stream.Read(buf, 0, buf.Length);
        if (n <= 1) return [];
        return buf[1..n];
    }

    public void DrainInput()
    {
        var buf = new byte[_inFull];
        _stream.ReadTimeout = 1;
        try
        {
            for (int i = 0; i < 64; i++)
                _stream.Read(buf, 0, buf.Length);
        }
        catch (TimeoutException) { }
        catch (IOException) { }
        finally { _stream.ReadTimeout = _timeoutMs; }
    }

    public void Dispose() => _stream.Dispose();
}

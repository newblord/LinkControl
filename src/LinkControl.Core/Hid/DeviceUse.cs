using System.Runtime.InteropServices;

namespace LinkControl.Core.Hid;

/// <summary>
/// Whether another program has a HID device open. Works for any software, known or not: Windows refuses an exclusive
/// open (no sharing) while any other handle to the device exists. The probe handle is closed straight away.
/// </summary>
public static class DeviceUse
{
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, OpenExisting = 3;
    private const int ErrorSharingViolation = 32;

    /// <summary>True if some other handle to the device exists (another program, or another part of this one).</summary>
    public static bool OpenElsewhere(string devicePath)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var h = CreateFileW(devicePath, GenericRead | GenericWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (h == -1)
            return Marshal.GetLastWin32Error() == ErrorSharingViolation;   // other errors: not a sign of another user
        CloseHandle(h);
        return false;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}

/// <summary>Another program has the device open; LinkControl doesn't share hardware.</summary>
public sealed class DeviceInUseException(string device) : IOException($"{device} is open in another program; LinkControl leaves it alone.")
{
    public string Device { get; } = device;
}

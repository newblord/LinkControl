using System.Diagnostics;
using Microsoft.Win32;

namespace LinkControl.Core.Sensors;

/// <summary>
/// PawnIO is the signed open-source kernel driver LibreHardwareMonitor uses for low-level reads
/// (AMD CPU temperature/power, motherboard Super I/O). LinkControl ships the official installer
/// (third_party/PawnIO) and runs it only when the user asks.
/// </summary>
public static class PawnIoDriver
{
    public const string ProjectUrl = "https://pawnio.eu";
    public const string SourceUrl = "https://github.com/namazso/PawnIO";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    /// <summary>Installed version, or null when PawnIO is not installed (same check LibreHardwareMonitor uses).</summary>
    public static Version? InstalledVersion()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = hklm.OpenSubKey(UninstallKey);
                if (key?.GetValue("DisplayVersion") is string s && Version.TryParse(s, out var v)) return v;
            }
            catch { /* registry view not available */ }
        }
        return null;
    }

    public static bool IsInstalled => InstalledVersion() is not null;

    /// <summary>Path of the bundled installer next to the app, or null if it wasn't shipped.</summary>
    public static string? BundledInstaller()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "PawnIO", "PawnIO_setup.exe");
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Runs the official installer with its normal UI and waits for it to finish.
    /// Returns true when PawnIO is installed afterwards.
    /// </summary>
    public static async Task<bool> RunInstallerAsync(string installerPath)
    {
        var psi = new ProcessStartInfo(installerPath) { UseShellExecute = true, Verb = "runas" };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start the PawnIO installer.");
        await proc.WaitForExitAsync();
        return IsInstalled;
    }
}

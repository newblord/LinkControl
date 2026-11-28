using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using LinkControl.Core.Diagnostics;
using LinkControl.Core.Updates;
using Forms = System.Windows.Forms;

namespace LinkControl.App;

public enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Installing, Failed }

/// <summary>Update checks, notifications and installs. See <see cref="UpdateService"/> for what is downloaded and how it's verified.</summary>
public partial class App
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(12);
    private DispatcherTimer? _updateTimer;
    private string? _notifiedTag;

    public UpdateState Update { get; private set; } = UpdateState.Idle;
    public ReleaseInfo? LatestRelease { get; private set; }
    public string UpdateMessage { get; private set; } = "";
    public double DownloadProgress { get; private set; }
    public event Action? UpdateChanged;

    /// <summary>Installed through the setup (has an uninstaller next to it); dev builds can't update themselves.</summary>
    public static bool IsInstalledCopy => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    private void StartUpdateChecks(bool justUpdated)
    {
        UpdateService.CurrentVersionText = Version;
        if (justUpdated) AppLog.Info($"Updated to {Version}");
        _updateTimer = new DispatcherTimer { Interval = UpdateInterval };
        _updateTimer.Tick += async (_, _) => { if (Settings.CheckForUpdates) await CheckForUpdatesAsync(userInitiated: false); };
        _updateTimer.Start();
        // First check shortly after start-up, once the hardware is connected.
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        first.Tick += async (_, _) =>
        {
            first.Stop();
            if (Settings.CheckForUpdates) await CheckForUpdatesAsync(userInitiated: false);
        };
        first.Start();
    }

    public async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (Update is UpdateState.Checking or UpdateState.Downloading or UpdateState.Installing) return;
        SetUpdate(UpdateState.Checking, "Checking for updates…");
        try
        {
            var latest = await UpdateService.GetLatestAsync();
            UpdateService.TryParseVersion(Version, out var current);
            if (latest is null || !UpdateService.IsNewer(latest.Version, current))
            {
                LatestRelease = null;
                SetUpdate(UpdateState.UpToDate, $"LinkControl {Version} is up to date (checked {DateTime.Now:HH:mm}).");
                return;
            }
            LatestRelease = latest;
            SetUpdate(UpdateState.Available, $"LinkControl {latest.Version.ToString(3)} is available (you have {Version}).");
            AppLog.Info($"Update available: {latest.Tag}");
            RebuildTrayMenu();

            if (Settings.AutoInstallUpdates && IsInstalledCopy && !userInitiated)
            {
                AppLog.Info("Installing the update automatically");
                await InstallUpdateAsync(askFirst: false);
            }
            else if (_notifiedTag != latest.Tag && _tray is not null)
            {
                _notifiedTag = latest.Tag;
                _tray.ShowBalloonTip(10000, "LinkControl update available",
                    $"Version {latest.Version.ToString(3)} is ready to install. Open Settings to see what's new.", Forms.ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Update check failed", ex);
            SetUpdate(UpdateState.Failed, $"Couldn't check for updates: {ex.Message}");
        }
    }

    /// <summary>
    /// Download and verify the installer, hand the hardware back to firmware control, release the single-instance
    /// lock, and run setup silently; setup starts the new version when it's done.
    /// </summary>
    public async Task InstallUpdateAsync(bool askFirst = true)
    {
        if (LatestRelease is not { } release || Update is UpdateState.Downloading or UpdateState.Installing) return;
        if (!IsInstalledCopy)
        {
            MessageBox.Show("This copy of LinkControl wasn't installed with the setup (for example a build from source), " +
                "so it can't update itself. The release page will open instead.", "LinkControl");
            OpenUrl(release.PageUrl);
            return;
        }
        if (askFirst && MessageBox.Show(
                $"Install LinkControl {release.Version.ToString(3)} now?\n\nLinkControl closes (fans, pump and lighting return to " +
                "hardware control for a few seconds), the update installs, and LinkControl starts again.",
                "LinkControl update", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

        string installer;
        try
        {
            SetUpdate(UpdateState.Downloading, $"Downloading {release.InstallerName}…");
            installer = await UpdateService.DownloadAsync(release, new Progress<double>(p =>
            {
                DownloadProgress = p;
                SetUpdate(UpdateState.Downloading, $"Downloading {release.InstallerName}… {p:P0}");
            }));
        }
        catch (Exception ex)
        {
            AppLog.Error("Update download failed", ex);
            SetUpdate(UpdateState.Failed, $"Update failed: {ex.Message}");
            return;
        }

        SetUpdate(UpdateState.Installing, "Installing the update…");
        AppLog.Info($"Starting installer for {release.Tag}");
        Engine.Stop();                                   // fans, pump, PSU and lighting back to hardware control
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        ReleaseSingleInstance();                         // setup checks this mutex; make sure it's gone first
        try
        {
            Process.Start(new ProcessStartInfo(installer, "/SILENT /SUPPRESSMSGBOXES /NORESTART /relaunch=1") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // Couldn't start setup: tell the user and start a fresh LinkControl so the hardware isn't left uncontrolled.
            AppLog.Error("Could not start the installer", ex);
            MessageBox.Show($"The update couldn't be started: {ex.Message}\n\nLinkControl will restart.", "LinkControl");
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
        }
        Shutdown();
    }

    public void OpenReleaseNotes() => OpenUrl(LatestRelease?.PageUrl ?? $"https://github.com/{IssueReport.Repository}/releases/latest");

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { AppLog.Error("Could not open the browser", ex); }
    }

    private void SetUpdate(UpdateState state, string message)
    {
        Update = state;
        UpdateMessage = message;
        UpdateChanged?.Invoke();
    }
}

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using LinkControl.Core.Diagnostics;
using LinkControl.Core.Engine;
using LinkControl.Core.Profiles;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace LinkControl.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private Forms.NotifyIcon? _tray;

    public ProfileStore Store { get; private set; } = null!;
    /// <summary>Power history and energy per day, fed from every engine snapshot that has PSU readings.</summary>
    public LinkControl.Core.Power.PowerMeter Power { get; private set; } = null!;
    /// <summary>CPU and GPU temperature and load over the last hour, for the System screen.</summary>
    public TempLoadHistory CpuHistory { get; } = new();
    public TempLoadHistory GpuHistory { get; } = new();
    public AppSettings Settings { get; private set; } = null!;
    public List<Profile> Profiles { get; private set; } = [];
    public Profile ActiveProfile { get; private set; } = null!;
    public ControlEngine Engine { get; private set; } = null!;
    public LcdService Lcd { get; private set; } = null!;
    public MainWindow? Window { get; private set; }
    public bool IsDemo { get; private set; }

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ThemeMode = ThemeMode.Dark;

        _singleInstance = new Mutex(true, @"Global\LinkControl.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("LinkControl is already running (check the system tray).", "LinkControl");
            Shutdown();
            return;
        }

        AppLog.Prune();
        AppLog.Info($"LinkControl {Version} starting");
        HookUnhandledExceptions();

        Store = new ProfileStore();
        Settings = Store.LoadSettings();
        Profiles = Store.LoadAll();
        if (Profiles.Count == 0) { Profiles = Defaults.BuiltIn().ToList(); Profiles.ForEach(Store.Save); }
        ActiveProfile = Profiles.FirstOrDefault(p => p.Name == Settings.ActiveProfile) ?? Profiles[0];

        // --demo is a one-off override and is never written back to settings.json.
        IsDemo = Settings.DemoMode || e.Args.Contains("--demo");
        Engine = new ControlEngine(ActiveProfile, Settings, IsDemo);
        Power = new LinkControl.Core.Power.PowerMeter(Path.Combine(Store.Root, "energy.json"));
        Engine.Updated += snap =>
        {
            var now = DateTime.Now;
            if (snap.Psu is { } psu) Power.Add(now, psu.OutputWatts, psu.InputWatts);
            CpuHistory.Add(now, snap.Cpu?.Temp ?? snap.CpuTemp, snap.Cpu?.Load ?? snap.CpuLoad);
            GpuHistory.Add(now, snap.Gpu?.Temp ?? snap.GpuTemp, snap.Gpu?.Load ?? snap.GpuLoad);
        };
        Engine.Start();
        Lcd = new LcdService(this);
        Lcd.Start();

        CreateTray();
        bool justUpdated = e.Args.Contains("--updated");
        StartUpdateChecks(justUpdated);

        // After an in-app update, come back the way LinkControl usually starts (normally in the tray).
        bool minimized = (e.Args.Contains("--minimized") || justUpdated) && Settings.StartMinimized;
        if (!minimized) ShowMainWindow();
        if (justUpdated && _tray is not null)
            _tray.ShowBalloonTip(5000, "LinkControl updated", $"Now running version {Version}.", Forms.ToolTipIcon.Info);
        Dispatcher.BeginInvoke(OfferReportForPreviousCrash, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Product version without the source-control suffix, e.g. "0.2.3".</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?").Split('+')[0];

    // ---------------------------------------------------------------- errors and problem reports

    private static string CrashMarker => Path.Combine(Path.GetDirectoryName(AppLog.Directory)!, "crash-pending.txt");

    private void HookUnhandledExceptions()
    {
        // UI thread: log, keep running, and offer a report.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            AppLog.Error("Unhandled UI error", args.Exception);
            OfferReport($"LinkControl hit an error:\n\n{args.Exception.Message}", $"Error: {args.Exception.Message}");
        };
        // Background threads: the process is going down. Log it and leave a marker so the next start can offer a report.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            AppLog.Error("Fatal error", ex);
            try { File.WriteAllText(CrashMarker, ex?.Message ?? "unknown error"); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("Unobserved task error", args.Exception);
            args.SetObserved();
        };
    }

    private void OfferReportForPreviousCrash()
    {
        if (!File.Exists(CrashMarker)) return;
        string msg;
        try { msg = File.ReadAllText(CrashMarker); File.Delete(CrashMarker); } catch { return; }
        OfferReport($"LinkControl closed unexpectedly last time:\n\n{msg}", $"Crash: {msg}");
    }

    private void OfferReport(string message, string issueTitle)
    {
        var answer = MessageBox.Show(
            $"{message}\n\nThe details are in the log. Open a pre-filled bug report on GitHub? You can review it before submitting.",
            "LinkControl", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes) ReportProblem(issueTitle, message);
    }

    /// <summary>Open a pre-filled GitHub issue (version, hardware, recent log; personal details removed) in the browser.</summary>
    public void ReportProblem(string title = "Problem report", string summary = "<!-- Describe the problem -->")
    {
        var s = Engine?.Latest;
        var hardware = new List<string>();
        if (s is not null)
        {
            hardware.Add(s.HubConnected ? $"{s.HubName}, firmware {s.HubFirmware}, {s.Devices.Count(d => d.Parent == "iCUE LINK")} LINK devices: "
                + string.Join(", ", s.Devices.Where(d => d.Parent == "iCUE LINK").GroupBy(d => d.Name).Select(g => $"{g.Count()}× {g.Key}")) : "No LINK hub");
            hardware.AddRange(s.Controllers.Select(c => $"{c.Name}, firmware {c.Firmware}, {c.Channels} channels"));
            hardware.Add(s.PsuName ?? "No PSU");
            if (s.Cpu?.Name is { } cpu) hardware.Add($"CPU: {cpu}");
            if (s.Gpu?.Name is { } gpu) hardware.Add($"GPU: {gpu}");
            hardware.Add($"PawnIO driver: {(s.PawnIoInstalled ? "installed" : "not installed")}");
        }
        if (IsDemo) hardware.Add("Demo mode");
        var body = IssueReport.BuildBody(summary, Version, hardware, AppLog.RecentEntries);
        var url = IssueReport.BuildUrl(title, body);
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { AppLog.Error("Could not open the browser", ex); }
    }

    public void ShowMainWindow()
    {
        Window ??= new MainWindow();
        Window.Show();
        if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
        Window.Activate();
    }

    public void SetActiveProfile(Profile p)
    {
        ActiveProfile = p;
        Settings.ActiveProfile = p.Name;
        Store.SaveSettings(Settings);
        Engine.ApplyProfile(p);
        RebuildTrayMenu();
        Window?.OnActiveProfileChanged();
    }

    /// <summary>Persist and push the active profile after an edit.</summary>
    public void ProfileEdited()
    {
        Store.Save(ActiveProfile);
        Engine.ApplyProfile(ActiveProfile);
    }

    public void SaveSettings()
    {
        Store.SaveSettings(Settings);
        Engine.ApplySettings(Settings);
    }

    public void ReloadProfiles()
    {
        Profiles = Store.LoadAll();
        RebuildTrayMenu();
    }

    public void ExitApp()
    {
        Engine.Stop();          // hands hub + PSU back to hardware control
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Lcd?.Dispose();      // screens go back to their own content
        Power?.Save(DateTime.Now);
        Engine?.Stop();
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    private void ReleaseSingleInstance()
    {
        if (_singleInstance is null) return;
        try { _singleInstance.ReleaseMutex(); } catch { }
        _singleInstance.Dispose();
        _singleInstance = null;
    }

    // ---------------------------------------------------------------- tray

    private void CreateTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Icon = BuildIcon(),
            Text = "LinkControl",
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowMainWindow();
        RebuildTrayMenu();
        Engine.Updated += snap => Dispatcher.BeginInvoke(() =>
        {
            if (_tray is null) return;
            var text = $"LinkControl - {snap.ProfileName}";
            if (snap.CoolantTemp is { } c) text += $"\nCoolant {c:0.0}°C";
            if (snap.CpuTemp is { } cpu) text += $"  CPU {cpu:0}°C";
            if (snap.FailSafe) text += "\n⚠ Fail-safe active";
            _tray.Text = text.Length > 127 ? text[..127] : text;
        });
    }

    private void RebuildTrayMenu()
    {
        if (_tray is null) return;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open LinkControl", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new Forms.ToolStripSeparator());
        foreach (var p in Profiles)
        {
            var item = new Forms.ToolStripMenuItem(p.Name) { Checked = p.Name == ActiveProfile?.Name };
            var profile = p;
            item.Click += (_, _) => SetActiveProfile(profile);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        if (LatestRelease is { } update)
        {
            menu.Items.Add($"Install update {update.Version.ToString(3)}", null, async (_, _) => await InstallUpdateAsync());
            menu.Items.Add(new Forms.ToolStripSeparator());
        }
        menu.Items.Add("Exit (return control to hardware)", null, (_, _) => ExitApp());
        _tray.ContextMenuStrip?.Dispose();
        _tray.ContextMenuStrip = menu;
    }

    // The app icon at the tray's size for the current DPI (16 px at 100%, 20 at 125%, 24 at 150%, ...).
    private static Drawing.Icon BuildIcon()
    {
        var res = GetResourceStream(new Uri("pack://application:,,,/Assets/LinkControl.ico"));
        using var stream = res!.Stream;
        return new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }

    public static void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
}

using System.Diagnostics;
using System.IO;
using System.Windows;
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
    public AppSettings Settings { get; private set; } = null!;
    public List<Profile> Profiles { get; private set; } = [];
    public Profile ActiveProfile { get; private set; } = null!;
    public ControlEngine Engine { get; private set; } = null!;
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

        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrashLog(args.Exception);
            MessageBox.Show(args.Exception.Message, "LinkControl error");
            args.Handled = true;
        };

        Store = new ProfileStore();
        Settings = Store.LoadSettings();
        Profiles = Store.LoadAll();
        if (Profiles.Count == 0) { Profiles = Defaults.BuiltIn().ToList(); Profiles.ForEach(Store.Save); }
        ActiveProfile = Profiles.FirstOrDefault(p => p.Name == Settings.ActiveProfile) ?? Profiles[0];

        // --demo is a one-off override and is never written back to settings.json.
        IsDemo = Settings.DemoMode || e.Args.Contains("--demo");
        Engine = new ControlEngine(ActiveProfile, Settings, IsDemo);
        Engine.Start();

        CreateTray();

        bool minimized = e.Args.Contains("--minimized") && Settings.StartMinimized;
        if (!minimized) ShowMainWindow();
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
        Engine?.Stop();
        _singleInstance?.Dispose();
        base.OnExit(e);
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
        menu.Items.Add("Exit (return control to hardware)", null, (_, _) => ExitApp());
        _tray.ContextMenuStrip?.Dispose();
        _tray.ContextMenuStrip = menu;
    }

    private static Drawing.Icon BuildIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var ring = new Drawing.Pen(Drawing.Color.FromArgb(0, 180, 255), 4);
            g.DrawEllipse(ring, 4, 4, 24, 24);
            using var hub = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 46, 136));
            g.FillEllipse(hub, 12, 12, 8, 8);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    private static void WriteCrashLog(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinkControl");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), $"{DateTime.Now:O}\n{ex}\n\n");
        }
        catch { }
    }

    public static void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
}

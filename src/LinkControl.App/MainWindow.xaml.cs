using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LinkControl.App.Controls;
using LinkControl.Core.Engine;
using LinkControl.Core.Lighting;
using LinkControl.Core.Profiles;
using LinkControl.Core.Sensors;
using Forms = System.Windows.Forms;

namespace LinkControl.App;

public partial class MainWindow : Window
{
    private const string TaskName = "LinkControl";
    private readonly App _app = App.Current;
    private readonly ObservableCollection<DeviceVm> _devices = [];
    private readonly ObservableCollection<ColorVm> _colors = [];
    private readonly List<Rgb> _wheel = [];
    private bool _loading;
    private string _deviceKey = "";
    private readonly PsuRowVm _psuRow = new();
    private string _sensorKey = "";
    private int _colorSlot;
    private EngineSnapshot? _snap;
    private readonly System.Windows.Threading.DispatcherTimer _saveTimer;

    public MainWindow()
    {
        // Control events (e.g. Slider.ValueChanged) fire during XAML load; ignore them until we're built.
        _loading = true;
        InitializeComponent();
        // Home: Fans, Memory and AIO Cooler sections, then the power supply, then anything else.
        var grouped = new System.Windows.Data.ListCollectionView(_devices) { Filter = o => o is DeviceVm { IsOther: false } };
        grouped.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(DeviceVm.GroupOrder), System.ComponentModel.ListSortDirection.Ascending));
        grouped.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(DeviceVm.Group)));
        DeviceList.ItemsSource = grouped;
        DevPsuRow.DataContext = _psuRow;
        OtherDeviceList.ItemsSource = new System.Windows.Data.ListCollectionView(_devices) { Filter = o => o is DeviceVm { IsOther: true } };
        // Preview only devices with LEDs (Commander PRO fan headers, RX fans without RGB, ...).
        var lightView = new System.Windows.Data.ListCollectionView(_lightRows);
        lightView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(LightRowVm.Section)));
        LightList.ItemsSource = lightView;
        LightPreview.ItemsSource = lightView;
        LightAllRow.Content = _lightAll;
        LightColors.ItemsSource = _colors;
        foreach (var (label, _) in SensorKindFilters)
        {
            var chip = new RadioButton { Style = (Style)FindResource("Chip"), GroupName = "SensorKind", Content = label, IsChecked = label == "All" };
            chip.Checked += SensorFilter_Changed;
            SensorKinds.Children.Add(chip);
        }
        PinnedList.ItemsSource = _pinnedRows;
        var coolView = new System.Windows.Data.ListCollectionView(_coolRows);
        coolView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(CoolRowVm.Section)));
        CoolList.ItemsSource = coolView;

        _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _app.ProfileEdited(); };

        CoolSource.ItemsSource = Enum.GetValues<SensorSource>();
        foreach (var fx in EffectOrder)
        {
            var chip = new RadioButton { Style = (Style)FindResource("Chip"), GroupName = "LightEffect", Content = DisplayNames.Of(fx), Tag = fx };
            chip.Checked += LightEffect_Checked;
            LightEffects.Children.Add(chip);
        }
        LightSource.ItemsSource = Enum.GetValues<SensorSource>();
        PsuCurveSource.ItemsSource = Enum.GetValues<SensorSource>().Where(s => s != SensorSource.Custom).ToList();

        // Colour wheel: 12 hues plus white.
        for (int i = 0; i < 12; i++) _wheel.Add(Rgb.FromHsv(i * 30));
        _wheel.Add(new Rgb(255, 255, 255));
        ColorWheel.Segments = _wheel.Select(c => new RingSegment(BrushOf(c))).ToList();
        ColorWheel.SegmentClicked += WheelClicked;
        _loading = false;

        CoolCurve.Changed += Edited;
        PsuCurve.Changed += Edited;

        RefreshProfileLists();
        RebuildTargets([]);
        LoadSettingsUi();

        _app.Engine.Updated += OnSnapshot;
        _app.UpdateChanged += () => Dispatcher.BeginInvoke(RenderUpdate);
        LcdModeBox.ItemsSource = Enum.GetValues<LcdMode>();
        LcdRotationBox.ItemsSource = new[] { "Normal orientation", "Rotated 90°", "Rotated 180°", "Rotated 270°" };
        _app.Lcd.FrameRendered += frame => Dispatcher.BeginInvoke(() => LcdPreview.ImageSource = frame);
        RenderUpdate();
        _app.Engine.Logged += line => Dispatcher.BeginInvoke(() => AppendLog(line));
        foreach (var line in _app.Engine.LogLines) AppendLog(line);
        if (_app.Engine.Latest is { } s) OnSnapshot(s);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window keeps LinkControl running in the tray.
        e.Cancel = true;
        Hide();
    }

    private static SolidColorBrush BrushOf(Rgb c)
    {
        var b = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    // ================================================================= snapshot -> UI

    private void OnSnapshot(EngineSnapshot s) => Dispatcher.BeginInvoke(() => Render(s));

    private void Render(EngineSnapshot s)
    {
        _snap = s;
        var parts = new List<string>();
        if (s.HubConnected) parts.Add($"{s.HubName} · firmware {s.HubFirmware}");
        parts.AddRange(s.Controllers.Select(c => c.Name));
        HubStatusText.Text = parts.Count > 0
            ? $"{string.Join(" · ", parts)} · {s.Devices.Count} devices"
            : "No Corsair cooling controller found";
        HubDot.Fill = s.AnyCoolingConnected ? Theme.Green : Theme.Red;
        if (s.Paused)
        {
            var who = string.Join(", ", s.ConflictingSoftware!);
            HubStatusText.Text = $"Paused: {who} {(s.ConflictingSoftware!.Count == 1 ? "is" : "are")} running";
            HubDot.Fill = Theme.Amber;
        }
        ConflictBanner.Visibility = s.Paused ? Visibility.Visible : Visibility.Collapsed;
        var busy = s.Paused ? [] : s.BusyDevices ?? [];
        BusyBanner.Visibility = busy.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (busy.Count > 0)
        {
            BusyTitle.Text = string.Join("\n", busy);
            BusyText.Text = s.CanTakeOverHub
                ? "Another program has put the hub under its control, so LinkControl is leaving it alone: two programs driving one hub can lock it up. "
                  + "Close the other program (for example SignalRGB, OpenRGB or OpenLinkHub) and LinkControl connects within a few seconds. "
                  + "If nothing else is running, that control was left behind by a program that has closed; Take control anyway resets it."
                : "LinkControl doesn't share hardware with other programs, because two programs driving the same device can lock it up. "
                  + "Close the program that's using it (for example SignalRGB, OpenRGB, FanControl, or HWiNFO or AIDA64 monitoring Corsair devices) "
                  + "and LinkControl connects within a few seconds.";
            TakeOverHubButton.Visibility = s.CanTakeOverHub ? Visibility.Visible : Visibility.Collapsed;
        }
        if (s.Paused) ConflictTitle.Text = $"Paused while {string.Join(", ", s.ConflictingSoftware!)} {(s.ConflictingSoftware!.Count == 1 ? "is" : "are")} running";
        double critical = _app.Settings.CriticalCoolantC;

        // --- Dashboard gauges
        SetTempGauge(GCoolant, s.CoolantTemp, critical - 15, critical - 5, "0.0");
        CoolantSub.Text = $"critical at {critical:0} °C";
        SetTempGauge(GGpu, s.GpuTemp, 70, 83, "0");
        GpuSub.Text = s.GpuLoad is { } gl ? $"{gl:0}% load" : "";
        SetTempGauge(GCpu, s.CpuTemp, 75, 88, "0");
        CpuSub.Text = (s.CpuLoad is { } cl ? $"{cl:0}% load" : "")
                      + (s.CpuTemp is null ? (s.PawnIoInstalled ? " · no sensor" : " · install driver in System") : "")
                      + (s.Cpu?.PackagePower is { } cpw ? $" · {cpw:0} W" : "");
        double rated = RatedWatts(s.PsuModel ?? s.PsuName);
        // Power tab and Home's system power gauge only while a supported PSU is connected (PsuName is set while it's open).
        bool hasPsu = s.PsuName is not null;
        var psuVis = hasPsu ? Visibility.Visible : Visibility.Collapsed;
        if (PowerTab.Visibility != psuVis)
        {
            if (!hasPsu && PowerTab.IsSelected) Tabs.SelectedIndex = 0;
            PowerTab.Visibility = psuVis;
            HomePsuCard.Visibility = psuVis;
            HomeGauges.Columns = hasPsu ? 4 : 3;
        }
        if (s.Psu is { } p)
        {
            GPsu.Maximum = rated;
            GPsu.Value = p.OutputWatts;
            GPsu.Text = $"{p.OutputWatts:0}W";
            GPsu.SubText = $"of {rated:0} W";
            PsuSub.Text = p.InputWatts is { } pin ? $"{pin:0} W from wall · {p.EfficiencyPercent:0}% eff." : $"{p.InputVolts:0} V input";
        }
        else { GPsu.Value = 0; GPsu.Text = "–"; GPsu.SubText = null; PsuSub.Text = "no PSU"; }

        FailSafeBanner.Visibility = s.FailSafe ? Visibility.Visible : Visibility.Collapsed;
        FailSafeText.Text = $"Fail-safe active: {s.FailSafeReason}";

        // --- Devices (update in place to keep the UI calm)
        var key = string.Join(",", s.Devices.Select(d => $"{d.Serial}/{d.LedCount}/{d.Name}"));
        if (key != _deviceKey)
        {
            _deviceKey = key;
            _devices.Clear();
            foreach (var d in s.Devices) _devices.Add(new DeviceVm(d));
            RebuildTargets(s.Devices);
        }
        else for (int i = 0; i < s.Devices.Count; i++) _devices[i].Update(s.Devices[i]);
        NoDevicesText.Visibility = s.AnyCoolingConnected || s.Paused ? Visibility.Collapsed : Visibility.Visible;
        OtherDevicesHeader.Visibility = _devices.Any(d => d.IsOther) ? Visibility.Visible : Visibility.Collapsed;

        // PSU row: connected over its own USB cable, so it isn't part of s.Devices.
        if (s.Psu is { } ps)
        {
            DevPsuRow.Visibility = Visibility.Visible;
            double load = rated > 0 ? ps.OutputWatts / rated * 100 : 0;
            DevPsuRing.Value = Math.Clamp(load, 0, 100);
            DevPsuRing.Text = $"{load:0}%";
            _psuRow.Update(s.PsuName ?? "Power supply", s.PsuModel ?? s.PsuName ?? "Power supply");
            DevPsuSub.Text = (_psuRow.Name != _psuRow.ModelName ? $"{_psuRow.ModelName} · " : "") + $"USB · {rated:0} W · fan {(ps.FanSoftwareMode ? "software" : "hardware")} control";
            DevPsuRpm.Text = ps.FanRpm > 0 ? $"{ps.FanRpm:N0} rpm" : "stopped";
            DevPsuTemp.Text = $"{ps.CaseTempC:0.0} °C";
            DevPsuPower.Text = ps.InputWatts is { } win ? $"{ps.OutputWatts:0} W out · {win:0} W from wall" : $"{ps.OutputWatts:0} W out";
        }
        else DevPsuRow.Visibility = Visibility.Collapsed;

        var fans = _devices.Where(d => d.HasSpeed && !d.IsPump).ToList();
        var pumps = _devices.Where(d => d.IsPump).ToList();
        double fanDuty = fans.Count > 0 ? fans.Average(d => d.DutyValue) : 0;
        double pumpDuty = pumps.Count > 0 ? pumps.Average(d => d.DutyValue) : 0;

        // --- Cooling ring
        CoolRing.Value = fanDuty;
        CoolRing.InnerValue = pumpDuty;
        CoolRing.Text = $"{fanDuty:0}%";
        CoolRing.SubText = s.CoolantTemp is { } ct ? $"at {ct:0.0} °C" : "no coolant sensor";
        CoolRingFans.Text = $"Fans {fanDuty:0}%";
        CoolRingPump.Text = $"Pump {pumpDuty:0}%";

        // --- Sensor list for custom sources
        var sensorKey = string.Join(",", s.Temperatures.Select(t => t.Id));
        if (sensorKey != _sensorKey)
        {
            _sensorKey = sensorKey;
            var opts = s.Temperatures.Select(t => new SensorOption(t.Id, $"{t.Hardware} · {t.Name}")).ToList();
            _loading = true;
            CoolCustomSensor.ItemsSource = opts;
            LightCustomSensor.ItemsSource = opts;
            _loading = false;
            LoadCoolingUi();
            LoadLightingUi();
        }

        _lastSnapshot = s;
        RenderCooling(s);
        RenderLightRows();

        RenderPsu(s, rated);
        RenderSettingsStatus(s);
        RenderSystem(s);
    }

    // ================================================================= system

    private readonly ObservableCollection<SensorGroupVm> _sensorGroups = [];
    private readonly Dictionary<string, SensorRowVm> _sensorRows = [];
    private string _hardwareKey = "";
    private bool _installingPawnIo;

    private static readonly string[] KindOrder =
        ["Temperature", "Load", "Clock", "Power", "Voltage", "Current", "Fan", "Control", "Data", "SmallData", "Throughput"];

    private void RenderSystem(EngineSnapshot s)
    {
        if (SensorCardsLeft.ItemsSource is null) { SensorCardsLeft.ItemsSource = _cardsLeft; SensorCardsRight.ItemsSource = _cardsRight; MemoryModules.ItemsSource = _modules; }
        PawnIoBanner.Visibility = s.PawnIoInstalled || _app.IsDemo ? Visibility.Collapsed : Visibility.Visible;

        // CPU
        var cpu = s.Cpu;
        SysCpuName.Text = cpu?.Name ?? "CPU";
        SetTempGauge(SysCpuTemp, cpu?.Temp, 75, 88, "0");
        SysCpuTemp.SubText = cpu?.Temp is null ? (s.PawnIoInstalled ? "no sensor" : "needs PawnIO") : null;
        SysCpuLabels.Text = string.Join("\n", "Package power", "Avg clock", "Max clock", "Core voltage");
        SysCpuValues.Text = string.Join("\n",
            cpu?.PackagePower is { } pw ? $"{pw:0.0} W" : "–",
            cpu?.AvgClock is { } ac ? $"{ac:N0} MHz" : "–",
            cpu?.MaxClock is { } mc ? $"{mc:N0} MHz" : "–",
            cpu?.CoreVoltage is { } cv ? $"{cv:0.000} V" : "–");
        SysCpuLoad.Value = cpu?.Load ?? 0;
        SysCpuLoadText.Text = cpu?.Load is { } l ? $"{l:0}%" : "–";

        // GPU: outer ring core temp, inner ring hot spot
        var gpu = s.Gpu;
        SysGpuName.Text = gpu?.Name ?? "GPU";
        SetTempGauge(SysGpuTemp, gpu?.Temp, 70, 83, "0");
        SysGpuTemp.InnerValue = gpu?.HotSpot ?? 0;
        SysGpuTemp.SubText = gpu?.HotSpot is { } hs ? $"hot spot {hs:0}°" : null;
        SysGpuLabels.Text = string.Join("\n", "Load", "Power", "Core clock", "Memory clock", "Memory temp", "Fan");
        SysGpuValues.Text = string.Join("\n",
            gpu?.Load is { } gl ? $"{gl:0}%" : "–",
            gpu?.Power is { } gp ? $"{gp:0.0} W" : "–",
            gpu?.CoreClock is { } cc ? $"{cc:N0} MHz" : "–",
            gpu?.MemoryClock is { } mm ? $"{mm:N0} MHz" : "–",
            gpu?.MemoryTemp is { } mt ? $"{mt:0} °C" : "–",
            gpu?.FanRpm is { } fr ? $"{fr:N0} rpm" + (gpu.FanPercent is { } fp ? $" · {fp:0}%" : "") : "–");
        if (gpu?.VramUsedMb is { } used && gpu.VramTotalMb is { } total && total > 0)
        {
            SysVram.Value = used / total * 100;
            SysVramText.Text = $"{used / 1024:0.0} / {total / 1024:0.0} GB";
        }
        else { SysVram.Value = 0; SysVramText.Text = "–"; }

        // Memory
        if (s.Memory is { UsedGb: { } mu, AvailableGb: { } ma } m)
        {
            SysMem.Value = m.LoadPercent ?? mu / (mu + ma) * 100;
            SysMem.Text = $"{SysMem.Value:0}%";
            SysMemText.Text = $"{mu:0.0} / {mu + ma:0.0} GB";
            SysMemSub.Text = $"{ma:0.0} GB available";
        }
        else { SysMem.Value = 0; SysMem.Text = "–"; SysMemText.Text = "–"; SysMemSub.Text = ""; }

        // Driver (shown in Settings)
        var ver = _app.IsDemo ? null : PawnIoDriver.InstalledVersion();
        StatusRing(SysDriver, s.PawnIoInstalled, s.PawnIoInstalled ? "OK" : "–", warnOnly: true);
        SysDriverText.Text = _app.IsDemo ? "Demo mode" : ver is not null ? $"Installed · {ver}" : "Not installed";
        SysDriverSub.Text = ver is not null ? "CPU and motherboard sensors enabled" : "CPU temperature, power and motherboard sensors are off";
        SetDriverInstall.Visibility = ver is null && !_app.IsDemo ? Visibility.Visible : Visibility.Collapsed;

        RenderSystemCharts();

        // Full sensor list: rebuild the structure only when the sensor set changes.
        var key = string.Join("|", s.Hardware.Select(h => h.Name + ":" + h.Sensors.Count));
        if (key != _hardwareKey)
        {
            _hardwareKey = key;
            // Keep each device open or closed across rebuilds; CPU and GPU start open.
            foreach (var old in _sensorGroups) _groupOpen[old.Title] = old.IsExpanded;
            _sensorGroups.Clear();
            _sensorRows.Clear();
            var pinned = _app.Settings.PinnedSensors.ToHashSet();
            _modules.Clear();
            // "Total Memory" and "Virtual Memory" are what the Memory card's usage already shows; leave them out.
            foreach (var hw in s.Hardware.Where(h => !(h.Type == "Memory" && IsMemorySummary(h.Name))))
            {
                bool open = _groupOpen.TryGetValue(hw.Name, out var o) ? o : hw.Type.StartsWith("Cpu") || hw.Type.StartsWith("Gpu");
                var g = new SensorGroupVm(hw.Name, hw.Type, open);
                foreach (var r in hw.Sensors.OrderBy(r => Array.IndexOf(KindOrder, r.Kind) is var i && i >= 0 ? i : 99).ThenBy(r => NaturalKey(r.Name)))
                {
                    var row = new SensorRowVm(r.Id, r.Name, r.Kind, hw.Name) { IsPinned = pinned.Contains(r.Id) };
                    _sensorRows[r.Id] = row;
                    g.Rows.Add(row);
                }
                _sensorGroups.Add(g);
                if (g.IsModule) _modules.Add(g);
            }
            RebuildPinned();
        }
        foreach (var hw in s.Hardware)
            foreach (var r in hw.Sensors)
                if (_sensorRows.TryGetValue(r.Id, out var row)) row.Update(r.Value, r.Min, r.Max);
        foreach (var stick in _modules) stick.Headline = stick.Rows.FirstOrDefault(r => r.Kind == "Temperature")?.Value ?? "";
        ApplySensorFilter();
    }

    private readonly ObservableCollection<SensorGroupVm> _modules = [];

    private static bool IsMemorySummary(string name) =>
        name.Contains("Virtual Memory", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Total Memory", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Generic Memory", StringComparison.OrdinalIgnoreCase);

    private readonly Dictionary<string, bool> _groupOpen = [];
    private readonly ObservableCollection<SensorRowVm> _pinnedRows = [];

    /// <summary>Type filter buttons and the sensor kinds each one shows.</summary>
    private static readonly (string Label, string[] Kinds)[] SensorKindFilters =
    [
        ("All", []),
        ("Temperature", ["Temperature"]),
        ("Fan", ["Fan", "Control"]),
        ("Power", ["Power", "Current", "Energy"]),
        ("Voltage", ["Voltage"]),
        ("Load", ["Load", "Level"]),
        ("Clock", ["Clock", "Frequency"]),
    ];

    private string[] SelectedKinds =>
        SensorKinds.Children.OfType<RadioButton>().FirstOrDefault(c => c.IsChecked == true)?.Content is string label
            ? SensorKindFilters.First(f => f.Label == label).Kinds
            : [];

    /// <summary>
    /// Shows the rows that match the search and type filter (and, unless "Show unchanging sensors" is on, that have
    /// changed since start-up; pinned ones always show). Devices with no matching rows are hidden; while searching,
    /// matching devices open so the results are visible.
    /// </summary>
    private void ApplySensorFilter()
    {
        if (!IsLoaded && _sensorGroups.Count == 0) return;
        var words = SensorSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var kinds = SelectedKinds;
        bool showAll = SensorShowAll.IsChecked == true;
        bool filtering = words.Length > 0 || kinds.Length > 0;

        bool Matches(SensorRowVm r) =>
            (kinds.Length == 0 || kinds.Contains(r.Kind))
            && words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                           || r.Group.Contains(w, StringComparison.OrdinalIgnoreCase)
                           || r.Kind.Contains(w, StringComparison.OrdinalIgnoreCase));

        int shown = 0, total = 0, hiddenStatic = 0;
        foreach (var g in _sensorGroups)
        {
            int n = 0;
            foreach (var r in g.Rows)
            {
                bool match = Matches(r);
                // A memory stick's readings (temperature, SPD values) often sit still; show them all.
                bool visible = match && (showAll || g.IsModule || !r.IsStatic || r.IsPinned);
                if (match && !visible) hiddenStatic++;
                r.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (visible) n++;
            }
            total += g.Rows.Count;
            shown += n;
            g.CountText = n == g.Rows.Count ? $"{n} sensors" : $"{n} of {g.Rows.Count}";
            g.Visibility = n > 0 || (g.IsModule && !filtering) ? Visibility.Visible : Visibility.Collapsed;
            g.RowsVisibility = g.IsExpanded || words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        PinnedSection.Visibility = _pinnedRows.Count > 0 && !filtering ? Visibility.Visible : Visibility.Collapsed;
        LayoutSensorCards();
        SensorNoMatch.Visibility = shown == 0 && _sensorGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SensorCountText.Text = $"{shown} of {total} sensors on {_sensorGroups.Count(g => g.Visibility == Visibility.Visible)} devices"
            + (hiddenStatic > 0 && !showAll ? $" · {hiddenStatic} unchanging hidden" : "");
    }

    private void SensorFilter_Changed(object sender, RoutedEventArgs e) => ApplySensorFilter();

    private readonly ObservableCollection<SensorGroupVm> _cardsLeft = [], _cardsRight = [];
    private string _cardLayoutKey = "";

    /// <summary>
    /// Device cards go in two columns, each card added to whichever column is shorter so far (by visible rows),
    /// keeping the original order within a column. Only redone when what's visible or open changes.
    /// </summary>
    private void LayoutSensorCards()
    {
        static int Height(SensorGroupVm g) =>
            g.Visibility != Visibility.Visible ? 0
            : 3 + (g.RowsVisibility == Visibility.Visible ? 1 + g.Rows.Count(r => r.Visibility == Visibility.Visible) : 0);
        var key = string.Join(",", _sensorGroups.Select(g => $"{g.Title}:{Height(g)}"));
        if (key == _cardLayoutKey) return;
        _cardLayoutKey = key;
        _cardsLeft.Clear();
        _cardsRight.Clear();
        int left = 0, right = 0;
        foreach (var g in _sensorGroups.Where(g => g.Visibility == Visibility.Visible && !g.IsModule))
        {
            if (left <= right) { _cardsLeft.Add(g); left += Height(g); }
            else { _cardsRight.Add(g); right += Height(g); }
        }
    }

    private void SensorGroup_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SensorGroupVm g) return;
        g.IsExpanded = !g.IsExpanded;
        _groupOpen[g.Title] = g.IsExpanded;
        ApplySensorFilter();
    }

    private void SensorExpandAll_Click(object sender, RoutedEventArgs e) => SetAllGroups(true);
    private void SensorCollapseAll_Click(object sender, RoutedEventArgs e) => SetAllGroups(false);

    private void SetAllGroups(bool open)
    {
        foreach (var g in _sensorGroups) { g.IsExpanded = open; _groupOpen[g.Title] = open; }
        ApplySensorFilter();
    }

    private void PinSensor_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not SensorRowVm row) return;
        row.IsPinned = !row.IsPinned;
        var list = _app.Settings.PinnedSensors;
        list.Remove(row.Id);
        if (row.IsPinned) list.Add(row.Id);
        _app.SaveSettings();
        RebuildPinned();
        ApplySensorFilter();
    }

    /// <summary>Pinned rows in the order they were pinned (ids of sensors that aren't present are kept for later).</summary>
    private void RebuildPinned()
    {
        _pinnedRows.Clear();
        foreach (var id in _app.Settings.PinnedSensors)
            if (_sensorRows.TryGetValue(id, out var row)) _pinnedRows.Add(row);
    }

    private TimeSpan SysWindow => SysWin60.IsChecked == true ? TimeSpan.FromMinutes(60)
        : SysWin30.IsChecked == true ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(10);

    private void SysWindow_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) RenderSystemCharts(); }

    private void RenderSystemCharts()
    {
        var now = DateTime.Now;
        SysCpuChart.SetData(_app.CpuHistory.Points(SysWindow, now), SysWindow, now);
        SysGpuChart.SetData(_app.GpuHistory.Points(SysWindow, now), SysWindow, now);
    }

    /// <summary>Sort key that orders "Core #2" before "Core #10" (numbers padded to 6 digits).</summary>
    private static string NaturalKey(string s) => Regex.Replace(s, @"\d+", m => m.Value.PadLeft(6, '0'));

    private async void InstallPawnIo_Click(object sender, RoutedEventArgs e)
    {
        if (_installingPawnIo) return;
        var installer = PawnIoDriver.BundledInstaller();
        if (installer is null)
        {
            if (MessageBox.Show("The PawnIO installer isn't bundled with this build. Open pawnio.eu to download it?", "LinkControl",
                    MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(PawnIoDriver.ProjectUrl) { UseShellExecute = true });
            return;
        }

        if (MessageBox.Show(
                "This opens the official PawnIO 2.2.0 setup (signed by namazso).\n\n" +
                "PawnIO is a free, open-source driver that lets LinkControl read CPU temperature, power and clocks, " +
                "and your motherboard's sensors. You can uninstall it later from Windows Settings → Apps.\n\nContinue?",
                "Install CPU sensor driver", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            return;

        _installingPawnIo = true;
        try
        {
            bool ok = await PawnIoDriver.RunInstallerAsync(installer);
            if (ok)
            {
                _app.Engine.ReloadSensors();
                MessageBox.Show("PawnIO is installed. CPU and motherboard sensors will appear within a few seconds.", "LinkControl");
            }
            else MessageBox.Show("PawnIO wasn't installed. You can try again at any time.", "LinkControl");
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't run the PawnIO installer:\n" + ex.Message, "LinkControl");
        }
        finally { _installingPawnIo = false; }
    }

    private static void SetTempGauge(RingGauge g, double? t, double warm, double hot, string fmt)
    {
        g.Value = t ?? 0;
        g.Text = t is { } v ? v.ToString(fmt) + "°" : "–";
        g.Fill = Theme.ForTemp(t, warm, hot);
        g.Dashed = t is null;
    }

    private static double RatedWatts(string? psuName)
    {
        var m = psuName is null ? null : Regex.Match(psuName, @"(\d{3,4})i");
        return m is { Success: true } ? double.Parse(m.Groups[1].Value) : 1000;
    }

    private static double? ResolveTemp(SensorSource src, string? id, EngineSnapshot s) => src switch
    {
        SensorSource.Coolant => s.CoolantTemp,
        SensorSource.Cpu => s.CpuTemp,
        SensorSource.Gpu => s.GpuTemp,
        SensorSource.CpuGpuMax => Math.Max(s.CpuTemp ?? 0, s.GpuTemp ?? 0),
        SensorSource.PsuTemp => s.Psu?.CaseTempC,
        SensorSource.Custom => s.Temperatures.FirstOrDefault(t => t.Id == id)?.Value,
        _ => null,
    };

    private void RenderPsu(EngineSnapshot s, double rated)
    {
        var p = s.Psu;
        PsuNone.Visibility = p is null ? Visibility.Visible : Visibility.Collapsed;
        PsuPanel.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        PsuFanGrid.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        // The name from Home (if renamed), with the model beside it.
        PsuName.Text = s.PsuName ?? "Power supply";
        PsuModel.Text = s.PsuModel is { } model && model != s.PsuName ? model : "";
        if (p is null) return;

        double load = p.OutputWatts / rated * 100;
        GLoad.Value = load;
        GLoad.Text = $"{load:0}%";
        GLoad.SubText = $"{p.OutputWatts:0} W of {rated:0}";
        GEff.Value = p.EfficiencyPercent ?? 0;
        GEff.Text = p.EfficiencyPercent is { } e ? $"{e:0}%" : "–";
        GEff.SubText = p.InputWatts is { } w ? $"{w:0} W in" : null;
        SetTempGauge(GPsuTemp, p.CaseTempC, 50, 60, "0");
        GPsuTemp.SubText = $"VRM {p.VrmTempC:0}°";

        // Rails, with roughly how loaded each is. Limits are typical Corsair labels: +12V carries the full
        // rating; the minor rails are 25 A each on 1000 W+ units and 20 A below that.
        var railV = new[] { Rail0V, Rail1V, Rail2V };
        var railS = new[] { Rail0S, Rail1S, Rail2S };
        var railBar = new[] { Rail0Bar, Rail1Bar, Rail2Bar };
        var railP = new[] { Rail0P, Rail1P, Rail2P };
        double minor = rated >= 1000 ? 25 : 20;
        for (int i = 0; i < 3; i++)
        {
            if (i >= p.Rails.Count) { railV[i].Text = "–"; railS[i].Text = ""; railBar[i].Value = 0; railP[i].Text = ""; continue; }
            var r = p.Rails[i];
            double limit = i == 0 ? rated / 12 : minor;
            double pct = Math.Clamp(r.Amps / limit * 100, 0, 100);
            railV[i].Text = $"{r.Volts:0.00} V";
            railS[i].Text = $"{r.Amps:0.0} A · {r.Watts:0} W";
            railBar[i].Value = pct;
            railBar[i].Foreground = pct >= 85 ? Theme.Red : pct >= 65 ? Theme.Amber : Theme.Cyan;
            railP[i].Text = $"{pct:0}% of ~{limit:0} A";
            railP[i].ToolTip = "Approximate: based on the usual rail limits for this wattage, not read from the PSU.";
        }

        PsuLabels.Text = string.Join("\n", "Input", "From wall", "Fan", "+12V OCP", "Uptime", "Lifetime");
        PsuValues.Text = string.Join("\n",
            $"{p.InputVolts:0.0} V",
            p.InputWatts is { } pin ? $"{pin:0} W (estimated)" : "–",
            p.FanRpm > 0 ? $"{p.FanRpm:N0} rpm" : "stopped",
            p.MultiRailOcp ? "multi-rail" : "single-rail",
            $"{(int)p.Uptime.TotalDays} d {p.Uptime.Hours} h",
            $"{p.TotalUptime.TotalHours:N0} h");

        RenderEnergy();
        RenderPowerChart();
        RenderPsuFan(s);
    }

    private TimeSpan PowerWindow => PowerWin60.IsChecked == true ? TimeSpan.FromMinutes(60)
        : PowerWin30.IsChecked == true ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(10);

    private void PowerWindow_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) RenderPowerChart(); }

    private void RenderPowerChart()
    {
        var now = DateTime.Now;
        var samples = _app.Power.Samples(PowerWindow, now);
        PowerChart.SetData(samples, PowerWindow, now);
        if (samples.Count == 0) { PowerStats.Text = ""; return; }
        var outW = samples.Select(x => x.OutputWatts).ToList();
        PowerStats.Text = $"Output over this period: min {outW.Min():0} W · average {outW.Average():0} W · max {outW.Max():0} W";
    }

    private void RenderEnergy()
    {
        var now = DateTime.Now;
        var set = _app.Settings;
        double today = _app.Power.KwhOn(now), session = _app.Power.SessionKwh;
        double week = _app.Power.KwhLastDays(now, 7), month = _app.Power.KwhLastDays(now, 30);
        bool price = set.EnergyPricePerKwh > 0;
        string Cost(double kwh) => price ? $" · {set.EnergyCurrency}{kwh * set.EnergyPricePerKwh:0.00}" : "";

        EnergyToday.Text = Kwh(today);
        EnergyTodayCost.Text = price ? $"{set.EnergyCurrency}{today * set.EnergyPricePerKwh:0.00} so far" : "";
        EnergyTodayCost.Visibility = price ? Visibility.Visible : Visibility.Collapsed;
        EnergyValues.Text = string.Join("\n", Kwh(session) + Cost(session), Kwh(week) + Cost(week), Kwh(month) + Cost(month));
        EnergyHint.Visibility = price ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Kwh(double kwh) => kwh < 1 ? $"{kwh * 1000:0} Wh" : $"{kwh:0.00} kWh";

    /// <summary>PSU fan status line, and the live marker on the curve in Curve mode.</summary>
    private void RenderPsuFan(EngineSnapshot s)
    {
        if (s.Psu is not { } p) return;
        var cfg = _app.ActiveProfile.Psu;
        string rpm = p.FanRpm > 0 ? $"{p.FanRpm:N0} rpm" : "stopped";
        switch (cfg.FanMode)
        {
            case PsuFanMode.Fixed:
                PsuFanStatus.Text = $"Fixed at {cfg.FixedDuty}% · fan {rpm}";
                break;
            case PsuFanMode.Curve:
            {
                double? t = ResolveTemp(cfg.Curve.Source, null, s);
                string src = cfg.Curve.Source == SensorSource.CpuGpuMax ? "CPU/GPU" : DisplayNames.Of(cfg.Curve.Source);
                PsuFanStatus.Text = t is { } tc
                    ? $"{src} {tc:0.0} °C → curve {Math.Max(30, cfg.Curve.Evaluate(tc))}% · fan {rpm}"
                    : $"{src}: no reading · fan {rpm}";
                PsuCurve.SetLive(t, null, src);
                break;
            }
            default:
                PsuFanStatus.Text = p.FanRpm > 0
                    ? $"The PSU controls its own fan: {rpm} at {p.CaseTempC:0} °C."
                    : $"The PSU controls its own fan: stopped (zero-RPM) at {p.CaseTempC:0} °C.";
                break;
        }
    }

    private void TakeOverHub_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(
                "Take control of the LINK hub even though it's marked as controlled by another program?\n\n"
                + "Only do this if no other RGB or fan software is running. Two programs driving the hub at once can lock it up.",
                "LinkControl", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            _app.Engine.TakeOverHub();
    }

    private void ReportProblem_Click(object sender, RoutedEventArgs e) => _app.ReportProblem();

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await _app.CheckForUpdatesAsync(userInitiated: true);
    private async void InstallUpdate_Click(object sender, RoutedEventArgs e) => await _app.InstallUpdateAsync();
    private void ReleaseNotes_Click(object sender, RoutedEventArgs e) => _app.OpenReleaseNotes();

    private void RenderUpdate()
    {
        UpdateText.Text = _app.Update == UpdateState.Idle
            ? $"LinkControl {App.Version}{(App.IsInstalledCopy ? "" : " (built from source: updates open the release page)")}"
            : _app.UpdateMessage;
        UpdateText.Foreground = _app.Update switch
        {
            UpdateState.Available => Theme.Green,
            UpdateState.Failed => Theme.Amber,
            _ => Theme.Muted,
        };
        InstallUpdateBtn.Visibility = _app.Update == UpdateState.Available ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdateBtn.Content = _app.LatestRelease is { } r ? $"Install {r.Version.ToString(3)}" : "Install update";
        CheckUpdateBtn.IsEnabled = _app.Update is not (UpdateState.Checking or UpdateState.Downloading or UpdateState.Installing);
    }

    /// <summary>Lines added while Settings wasn't showing can't scroll it; jump to the newest when it appears.</summary>
    private void LogBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (LogBox.IsVisible) Dispatcher.BeginInvoke(LogBox.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(LogBox.Text); }
        catch (Exception ex) { Core.Diagnostics.AppLog.Error("Could not copy the log", ex); }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        System.IO.Directory.CreateDirectory(Core.Diagnostics.AppLog.Directory);
        App.OpenFolder(Core.Diagnostics.AppLog.Directory);
    }

    private void Lcd_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (LcdModeBox.SelectedItem is LcdMode mode) _app.Settings.LcdMode = mode;
        if (LcdRotationBox.SelectedIndex >= 0) _app.Settings.LcdRotation = LcdRotationBox.SelectedIndex;
        _app.SaveSettings();
    }

    private void LcdBrightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _app.Settings.LcdBrightness = (int)LcdBrightness.Value;
        LcdBrightnessLabel.Text = $"Brightness: {_app.Settings.LcdBrightness}%";
        _app.SaveSettings();
    }

    private string _adapterKey = "";

    /// <summary>One accessory picker per iCUE LINK Adapter on the chain.</summary>
    private void RenderAdapters(EngineSnapshot s)
    {
        var adapters = s.Devices.Where(d => d.Kind == Core.Devices.Link.LinkKind.Adapter).ToList();
        var key = string.Join(",", adapters.Select(a => a.Serial));
        if (key == _adapterKey) return;
        _adapterKey = key;
        AdapterPanel.Visibility = adapters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AdapterList.Children.Clear();
        foreach (var a in adapters)
        {
            var box = new ComboBox
            {
                ItemsSource = Core.Devices.Link.LinkAdapterCatalog.Accessories,
                DisplayMemberPath = "Name",
                Margin = new Thickness(0, 2, 0, 8),
            };
            int current = _app.Settings.LinkAdapters.GetValueOrDefault(a.Serial, 0);
            box.SelectedItem = Core.Devices.Link.LinkAdapterCatalog.Find(current);
            var serial = a.Serial;
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is not Core.Devices.Link.AdapterAccessory acc) return;
                if (acc.Id == 0) _app.Settings.LinkAdapters.Remove(serial); else _app.Settings.LinkAdapters[serial] = acc.Id;
                _app.SaveSettings();
            };
            AdapterList.Children.Add(new TextBlock { Text = $"Adapter on channel {a.Channel}", Style = (Style)FindResource("Label") });
            AdapterList.Children.Add(box);
        }
    }

    private void RenderSettingsStatus(EngineSnapshot s)
    {
        RenderAdapters(s);
        var screens = _app.Lcd.Connected;
        LcdStatus.Text = screens.Count > 0 ? $"{string.Join(", ", screens)} connected" : "No LCD screen connected. Preview of what it would show:";
        int errors = Core.Diagnostics.AppLog.ErrorCount;
        SetErrorsText.Text = errors == 0 ? "No errors this session." : $"{errors} error{(errors == 1 ? "" : "s")} this session; details are in the log.";
        SetDevicesText.Text = (s.HubConnected ? $"{s.HubName}, firmware {s.HubFirmware}\n" : "LINK hub: not connected\n")
                              + string.Concat(s.Controllers.Select(c => $"{c.Name}, firmware {c.Firmware} ({c.Channels} channel{(c.Channels == 1 ? "" : "s")}{(c.Probes > 0 ? $", {c.Probes} temp probe{(c.Probes == 1 ? "" : "s")}" : "")})\n"))
                              + (s.PsuName ?? "PSU: not connected")
                              + (_app.IsDemo ? "\n(demo mode: simulated hardware)" : "");
    }

    private static void StatusRing(RingGauge g, bool ok, string text, bool warnOnly = false)
    {
        g.Value = ok ? 100 : 0;
        g.Fill = ok ? Theme.Green : warnOnly ? Theme.Amber : Theme.Red;
        g.Track = ok ? Theme.Track : warnOnly ? Theme.Amber : Theme.Red;
        g.Dashed = !ok;
        g.Text = text;
    }

    private void AppendLog(string line)
    {
        LogBox.AppendText(line + Environment.NewLine);
        if (LogBox.LineCount > 400) LogBox.Text = string.Join(Environment.NewLine, LogBox.Text.Split(Environment.NewLine).TakeLast(300));
        LogBox.ScrollToEnd();
    }

    // ================================================================= profiles

    public void OnActiveProfileChanged()
    {
        RefreshProfileLists();
        LoadCoolingUi();
        LoadLightingUi();
        LoadPsuUi();
    }

    /// <summary>One chip per profile in the Cooling screen's profile bar; the active one is checked.</summary>
    private void RefreshProfileLists()
    {
        ProfileChips.Children.Clear();
        foreach (var profile in _app.Profiles)
        {
            var chip = new RadioButton
            {
                Style = (Style)FindResource("Chip"), GroupName = "Profile", Content = profile.Name, Tag = profile,
                IsChecked = profile == _app.ActiveProfile,
            };
            chip.Checked += (_, _) => { if (chip.Tag is Profile pr && pr != _app.ActiveProfile) _app.SetActiveProfile(pr); };
            ProfileChips.Children.Add(chip);
        }
    }

    private void ProfileNew_Click(object sender, RoutedEventArgs e)
    {
        var p = new Profile { Name = UniqueName("New profile") };
        _app.Store.Save(p);
        _app.ReloadProfiles();
        _app.SetActiveProfile(_app.Profiles.First(x => x.Name == p.Name));
    }

    private void ProfileDuplicate_Click(object sender, RoutedEventArgs e)
    {
        var p = _app.ActiveProfile.Clone();
        p.Name = UniqueName(_app.ActiveProfile.Name + " copy");
        _app.Store.Save(p);
        _app.ReloadProfiles();
        _app.SetActiveProfile(_app.Profiles.First(x => x.Name == p.Name));
    }

    private void ProfileDelete_Click(object sender, RoutedEventArgs e)
    {
        var p = _app.ActiveProfile;
        if (_app.Profiles.Count <= 1) { MessageBox.Show("Keep at least one profile.", "LinkControl"); return; }
        if (MessageBox.Show($"Delete profile \"{p.Name}\"?", "LinkControl", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _app.Store.Delete(p.Name);
        _app.ReloadProfiles();
        _app.SetActiveProfile(_app.Profiles[0]);
    }

    private void ProfileRename_Click(object sender, RoutedEventArgs e)
    {
        ProfileRenameBox.Text = _app.ActiveProfile.Name;
        ProfileRenameError.Text = "";
        ProfileChips.Visibility = Visibility.Collapsed;
        ProfileRenamePanel.Visibility = Visibility.Visible;
        ProfileRenameBox.Focus();
        ProfileRenameBox.SelectAll();
    }

    private void ProfileRenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitProfileRename();
        else if (e.Key == Key.Escape) EndProfileRename();
    }

    private void ProfileRenameBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ProfileRenamePanel.Visibility == Visibility.Visible) CommitProfileRename();
    }

    private void CommitProfileRename()
    {
        var name = ProfileRenameBox.Text.Trim();
        var current = _app.ActiveProfile;
        if (name.Length == 0 || name == current.Name) { EndProfileRename(); return; }
        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) { ProfileRenameError.Text = "That name can't be used for a file."; return; }
        if (_app.Profiles.Any(x => x != current && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ProfileRenameError.Text = "Another profile already has that name.";
            return;
        }
        EndProfileRename();
        _app.Store.Rename(current, name);
        _app.ReloadProfiles();
        _app.SetActiveProfile(_app.Profiles.First(x => x.Name == name));
    }

    private void EndProfileRename()
    {
        ProfileRenamePanel.Visibility = Visibility.Collapsed;
        ProfileChips.Visibility = Visibility.Visible;
        ProfileRenameError.Text = "";
        Keyboard.ClearFocus();
    }

    private string UniqueName(string baseName)
    {
        var name = baseName;
        for (int i = 2; _app.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{baseName} {i}";
        return name;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => App.OpenFolder(_app.Store.Root);

    // ================================================================= targets

    private void RebuildTargets(IReadOnlyList<DeviceState> devices)
    {
        static bool Speed(DeviceState d) => d.Kind is Core.Devices.Link.LinkKind.Fan or Core.Devices.Link.LinkKind.AioPump or Core.Devices.Link.LinkKind.Pump;

        RebuildCoolRows(devices.Where(Speed).ToList());
        RebuildLightRows();
        LoadCoolingUi();
        LoadLightingUi();
        LoadPsuUi();
    }

    // ================================================================= cooling

    private CoolingSettings? CurrentCooling()
    {
        var p = _app.ActiveProfile;
        return CoolSelected switch
        {
            Target { Kind: "fans" } => p.Fans,
            Target { Kind: "pumps" } => p.Pumps,
            Target { Kind: "device", Serial: { } s } => p.CoolingOverrides.GetValueOrDefault(s),
            _ => null,
        };
    }

    private void LoadCoolingUi()
    {
        _loading = true;
        var t = CoolSelected;
        bool isDevice = t?.Kind == "device";
        CoolOverride.Visibility = isDevice ? Visibility.Visible : Visibility.Collapsed;
        CoolOverride.IsChecked = isDevice && _app.ActiveProfile.CoolingOverrides.ContainsKey(t!.Serial!);
        var s = CurrentCooling();
        CoolEditor.IsEnabled = s is not null;
        // Device without override: show the group settings read-only.
        s ??= t?.IsPump == true ? _app.ActiveProfile.Pumps : _app.ActiveProfile.Fans;

        CoolModeCurve.IsChecked = s.Mode == CoolingMode.Curve;
        CoolModeFixed.IsChecked = s.Mode == CoolingMode.Fixed;
        CoolModeMax.IsChecked = s.Mode == CoolingMode.Max;
        CoolSource.SelectedItem = s.Source;
        CoolCustomSensor.SelectedItem = (CoolCustomSensor.ItemsSource as IEnumerable<SensorOption>)?.FirstOrDefault(o => o.Id == s.CustomSensorId);
        CoolFixed.Value = s.FixedDuty;
        CoolFixedLabel.Text = $"Fixed speed: {s.FixedDuty}%";
        CoolCurve.MinDuty = t?.IsPump == true ? 50 : 20;
        CoolCurve.Settings = s;
        CoolCurve.IsEnabled = CoolEditor.IsEnabled;
        UpdateCoolVisibility(s);
        var row = _coolRows.FirstOrDefault(r => r.IsSelected);
        bool pump = t?.IsPump == true;
        int n = _coolRows.Count(r => !r.IsGroup && r.Target.IsPump == pump);
        CoolEditTitle.Text = row?.Title ?? "All fans";
        CoolEditSub.Text = !isDevice
            ? $"Used by every {(pump ? "pump" : "fan")} that doesn't have its own settings ({n} connected)."
            : CoolOverride.IsChecked == true
                ? $"{row?.Channel} · has its own settings in this profile."
                : $"{row?.Channel} · follows {(pump ? "All pumps" : "All fans")}. Turn on separate settings to give it its own.";
        _loading = false;
        if (_lastSnapshot is { } snap) RenderCooling(snap);
    }

    private void UpdateCoolVisibility(CoolingSettings s)
    {
        CoolCurvePanel.Visibility = s.Mode == CoolingMode.Curve ? Visibility.Visible : Visibility.Collapsed;
        CoolFixedPanel.Visibility = s.Mode == CoolingMode.Fixed ? Visibility.Visible : Visibility.Collapsed;
        CoolCustomSensor.Visibility = s.Source == SensorSource.Custom ? Visibility.Visible : Visibility.Collapsed;
        CoolCurve.Opacity = s.Mode == CoolingMode.Curve ? 1 : 0.35;
    }

    private readonly ObservableCollection<CoolRowVm> _coolRows = [];
    private string _coolSelKey = "fans";
    private EngineSnapshot? _lastSnapshot;
    private Target? CoolSelected => _coolRows.FirstOrDefault(r => r.IsSelected)?.Target;

    private static string CoolKey(Target t) => t.Kind == "device" ? t.Serial! : t.Kind;

    /// <summary>Cooling list: "All fans" then each fan, "All pumps" then each pump (the section is named like Home's).</summary>
    private void RebuildCoolRows(List<DeviceState> devices)
    {
        static bool IsPump(DeviceState d) => d.Kind is Core.Devices.Link.LinkKind.AioPump or Core.Devices.Link.LinkKind.Pump;
        // A renamed device still says what it is.
        static string Where(DeviceState d) => (d.IsRenamed ? d.Model.Replace("iCUE LINK ", "") + " · " : "")
                                              + (d.Parent == "iCUE LINK" ? $"Channel {d.Channel}" : d.Parent);
        var fans = devices.Where(d => !IsPump(d)).ToList();
        var pumps = devices.Where(IsPump).ToList();
        string pumpSection = pumps.Count > 0 && pumps.All(d => d.Kind == Core.Devices.Link.LinkKind.AioPump) ? "AIO Cooler" : "Pumps";

        _coolRows.Clear();
        _coolRows.Add(new CoolRowVm(new("All fans", "fans"), "Fans", "All fans"));
        foreach (var d in fans) _coolRows.Add(new CoolRowVm(new(d.Name, "device", d.Serial), "Fans", d.Name, Where(d), d.Model));
        // A system without a pump doesn't need the pump settings; they're still shown when nothing is connected.
        if (pumps.Count > 0 || devices.Count == 0)
        {
            _coolRows.Add(new CoolRowVm(new("All pumps", "pumps", IsPump: true), pumpSection, "All pumps"));
            foreach (var d in pumps) _coolRows.Add(new CoolRowVm(new(d.Name, "device", d.Serial, true), pumpSection, d.Name, Where(d), d.Model));
        }
        var sel = _coolRows.FirstOrDefault(r => CoolKey(r.Target) == _coolSelKey) ?? _coolRows[0];
        sel.IsSelected = true;
        _coolSelKey = CoolKey(sel.Target);
    }

    private void CoolRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not CoolRowVm row) return;
        foreach (var r in _coolRows) r.IsSelected = r == row;
        _coolSelKey = CoolKey(row.Target);
        LoadCoolingUi();
    }

    private string SourceName(CoolingSettings c) => c.Source switch
    {
        SensorSource.Custom => (CoolCustomSensor.ItemsSource as IEnumerable<SensorOption>)?.FirstOrDefault(o => o.Id == c.CustomSensorId)?.Label.Split(" · ").Last() ?? "Custom sensor",
        SensorSource.CpuGpuMax => "CPU/GPU",
        _ => DisplayNames.Of(c.Source),
    };

    private string Summary(CoolingSettings c) => c.Mode switch
    {
        CoolingMode.Fixed => $"Fixed {c.FixedDuty}%",
        CoolingMode.Max => "Max speed",
        _ => $"Curve · {SourceName(c)}",
    };

    /// <summary>Cooling screen: each row's settings summary and readings, plus the live readout and marker on the curve.</summary>
    private void RenderCooling(EngineSnapshot s)
    {
        var p = _app.ActiveProfile;
        var bySerial = new Dictionary<string, DeviceState>();
        foreach (var d in s.Devices) bySerial.TryAdd(d.Serial, d);
        DeviceState? Dev(CoolRowVm r) => r.Target.Serial is { } k ? bySerial.GetValueOrDefault(k) : null;
        bool Own(CoolRowVm r) => r.Target.Serial is { } k && p.CoolingOverrides.ContainsKey(k);

        foreach (var r in _coolRows)
        {
            if (r.IsGroup)
            {
                var members = _coolRows.Where(m => !m.IsGroup && m.Target.IsPump == r.Target.IsPump).ToList();
                int own = members.Count(Own);
                r.Detail = Summary(r.Target.IsPump ? p.Pumps : p.Fans) + (own > 0 ? $" · {own} with own settings" : "");
                var duties = members.Select(Dev).OfType<DeviceState>().Select(d => d.Duty).ToList();
                r.Duty = duties.Count > 0 ? $"{duties.Average():0}%" : "";
                r.Rpm = duties.Count > 1 ? "average" : "";
            }
            else
            {
                bool own = p.CoolingOverrides.TryGetValue(r.Target.Serial!, out var o);
                r.Detail = own ? $"{r.Channel} · own: {Summary(o!)}" : $"{r.Channel} · same as {(r.Target.IsPump ? "all pumps" : "all fans")}";
                r.DetailBrush = own ? Theme.Cyan : Theme.Muted;
                var d = Dev(r);
                r.Duty = d is null ? "" : $"{d.Duty}%";
                r.Rpm = d?.Rpm is { } rpm ? $"{rpm:N0} rpm" : "";
            }
        }

        // Live readout for the selected row. A device without its own settings runs on its group's curve.
        var t = CoolSelected;
        var c = CurrentCooling() ?? (t?.IsPump == true ? p.Pumps : p.Fans);
        double? temp = ResolveTemp(c.Source, c.CustomSensorId, s);
        int? running = null;
        string runText = "";
        if (t is { Kind: "device", Serial: { } serial })
        {
            if (bySerial.GetValueOrDefault(serial) is { } dev)
            {
                running = dev.Duty;
                runText = $"running {dev.Duty}%" + (dev.Rpm is { } rpm ? $" · {rpm:N0} rpm" : "");
            }
        }
        else if (t is not null)
        {
            // Group: average over the devices that actually follow it.
            var followers = _coolRows.Where(m => !m.IsGroup && m.Target.IsPump == t.IsPump && !Own(m)).Select(Dev).OfType<DeviceState>().ToList();
            if (followers.Count > 0)
            {
                running = (int)Math.Round(followers.Average(f => f.Duty));
                var rpms = followers.Select(f => f.Rpm).OfType<int>().ToList();
                string what = t.IsPump ? (followers.Count == 1 ? "pump" : "pumps") : (followers.Count == 1 ? "fan" : "fans");
                runText = $"{followers.Count} {what} running {(followers.Count > 1 ? "an average of " : "")}{running}%"
                    + (rpms.Count > 0 ? $" · {rpms.Average():N0} rpm" : "");
            }
        }
        string src = SourceName(c);
        string head = c.Mode switch
        {
            CoolingMode.Fixed => $"Fixed at {c.FixedDuty}%",
            CoolingMode.Max => "Max speed",
            _ => temp is { } tc ? $"{src} {tc:0.0} °C → curve {c.Evaluate(tc)}%" : $"{src}: no reading, so this runs at 100% for safety",
        };
        CoolLiveText.Text = runText.Length > 0 ? $"{head}     {runText}" : head;
        CoolCurve.SetLive(temp, c.Mode == CoolingMode.Curve ? running : null, src);
    }

    private void CoolOverride_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || CoolSelected is not { Kind: "device", Serial: { } serial } t) return;
        var p = _app.ActiveProfile;
        if (CoolOverride.IsChecked == true) p.CoolingOverrides[serial] = Clone(t.IsPump ? p.Pumps : p.Fans);
        else p.CoolingOverrides.Remove(serial);
        LoadCoolingUi();
        Edited();
    }

    private void CoolMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || CurrentCooling() is not { } s) return;
        s.Mode = sender == CoolModeFixed ? CoolingMode.Fixed : sender == CoolModeMax ? CoolingMode.Max : CoolingMode.Curve;
        UpdateCoolVisibility(s);
        Edited();
    }

    private void CoolField_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CurrentCooling() is not { } s) return;
        if (CoolSource.SelectedItem is SensorSource src) s.Source = src;
        if (CoolCustomSensor.SelectedItem is SensorOption o) s.CustomSensorId = o.Id;
        UpdateCoolVisibility(s);
        CoolCurve.Settings = s;
        Edited();
    }

    private void CoolFixed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || CurrentCooling() is not { } s) return;
        s.FixedDuty = (int)CoolFixed.Value;
        CoolFixedLabel.Text = $"Fixed speed: {s.FixedDuty}%";
        Edited();
    }

    private static CoolingSettings Clone(CoolingSettings s) => new()
    {
        Mode = s.Mode, FixedDuty = s.FixedDuty, Source = s.Source, CustomSensorId = s.CustomSensorId,
        Points = s.Points.Select(p => new CurvePoint(p.Temp, p.Duty)).ToList(),
    };

    // ================================================================= lighting

    private LightingSettings? CurrentLighting()
    {
        var p = _app.ActiveProfile;
        return LightSelected switch
        {
            Target { Kind: "all" } => p.Lighting,
            Target { Kind: "device", Serial: { } s } => p.LightingOverrides.GetValueOrDefault(s),
            _ => null,
        };
    }

    private void LoadLightingUi()
    {
        _loading = true;
        var t = LightSelected;
        bool isDevice = t?.Kind == "device";
        LightOverride.Visibility = isDevice ? Visibility.Visible : Visibility.Collapsed;
        LightOverride.IsChecked = isDevice && _app.ActiveProfile.LightingOverrides.ContainsKey(t!.Serial!);
        var port = isDevice ? _snap?.Devices.FirstOrDefault(d => d.Serial == t!.Serial && d.Kind == Core.Devices.Link.LinkKind.LedStrip) : null;
        LedCountPanel.Visibility = port is null ? Visibility.Collapsed : Visibility.Visible;
        if (port is not null)
        {
            LedCountSlider.Value = Math.Max(1, port.LedCount);
            LedCountLabel.Text = $"LEDs on this port: {port.LedCount}";
        }
        var s = CurrentLighting();
        bool editable = s is not null;
        LightEditor.IsEnabled = editable;
        ColorWheel.IsEnabled = editable;
        s ??= _app.ActiveProfile.Lighting;

        foreach (RadioButton chip in LightEffects.Children) chip.IsChecked = (LightingEffect)chip.Tag == s.Effect;
        _colors.Clear();
        foreach (var c in s.Colors) _colors.Add(new ColorVm(c));
        _colorSlot = Math.Clamp(_colorSlot, 0, Math.Max(0, _colors.Count - 1));
        LightSpeed.Value = s.Speed;
        LightBrightness.Value = s.Brightness;
        LightSource.SelectedItem = s.Source;
        LightCustomSensor.SelectedItem = (LightCustomSensor.ItemsSource as IEnumerable<SensorOption>)?.FirstOrDefault(o => o.Id == s.CustomSensorId);
        LightTempLow.Value = s.TempLow;
        LightTempHigh.Value = s.TempHigh;
        UpdateLightReadouts(s);
        UpdateLightVisibility(s);
        SelectSlot(_colorSlot);
        var row = SelectedLightRow;
        LightEditTitle.Text = row.Title;
        int n = _lightRows.Count;
        LightEditSub.Text = !isDevice
            ? $"Used by every device that doesn't have its own lighting ({n} connected)."
            : LightOverride.IsChecked == true
                ? $"{row.Device?.ChannelText} · has its own lighting in this profile."
                : $"{row.Device?.ChannelText} · follows All devices. Turn on separate lighting to give it its own.";
        _loading = false;
        RenderLightRows();
    }

    private void UpdateLightReadouts(LightingSettings s)
    {
        GBright.Value = s.Brightness;
        GBright.Text = $"{s.Brightness}%";
        GSpeed.Value = s.Speed;
        GSpeed.Text = s.Speed.ToString();
        LightRangeLabel.Text = $"Range: {s.TempLow:0} °C → {s.TempHigh:0} °C (first → last color)";
    }

    /// <summary>Effect buttons, roughly from simplest to busiest; Off last.</summary>
    private static readonly LightingEffect[] EffectOrder =
    [
        LightingEffect.Static, LightingEffect.Breathing, LightingEffect.ColorShift, LightingEffect.ColorWave,
        LightingEffect.Spinner, LightingEffect.Marquee, LightingEffect.Rainbow, LightingEffect.RainbowWave,
        LightingEffect.Temperature, LightingEffect.Off,
    ];

    private static bool UsesSpeed(LightingEffect e) => e is not (LightingEffect.Off or LightingEffect.Static or LightingEffect.Temperature);

    /// <summary>One line under the effect buttons saying what the colours do in this effect.</summary>
    private static string EffectHint(LightingEffect e) => e switch
    {
        LightingEffect.Static => "One color, or a gradient across each device when you add more.",
        LightingEffect.Breathing => "Fades in and out, one color after another.",
        LightingEffect.ColorShift => "Blends smoothly from each color to the next.",
        LightingEffect.ColorWave => "Your colors flow along the whole chain of devices.",
        LightingEffect.Spinner => "First color spins around each device; the second is a dim background.",
        LightingEffect.Marquee => "The first two colors chase each other around each device.",
        LightingEffect.Rainbow => "Every color cycling on each device. Doesn't use your colors.",
        LightingEffect.RainbowWave => "A rainbow flowing along the whole chain of devices. Doesn't use your colors.",
        LightingEffect.Temperature => "First color when cool, last color when hot, blending in between.",
        _ => "",
    };

    private void UpdateLightVisibility(LightingSettings s)
    {
        static Visibility Show(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        bool off = s.Effect == LightingEffect.Off;
        LightTempPanel.Visibility = Show(s.Effect == LightingEffect.Temperature);
        LightCustomSensor.Visibility = Show(s.Source == SensorSource.Custom);
        LightColorPanel.Visibility = Show(UsesColors(s.Effect));
        LightSpeedPanel.Visibility = Show(UsesSpeed(s.Effect));
        LightBrightPanel.Visibility = Show(!off);
        LightOffText.Visibility = Show(off);
        LightEffectHint.Text = EffectHint(s.Effect);
        LightEffectHint.Visibility = Show(LightEffectHint.Text.Length > 0);
    }

    private void LightEffect_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || CurrentLighting() is not { } s || ((FrameworkElement)sender).Tag is not LightingEffect fx) return;
        s.Effect = fx;
        UpdateLightVisibility(s);
        RenderLightRows();
        Edited();
    }

    private void SelectSlot(int index)
    {
        _colorSlot = index;
        for (int i = 0; i < _colors.Count; i++) _colors[i].IsSelected = i == index;
        var hex = index < _colors.Count ? _colors[index].Hex : "#FFFFFF";
        var rgb = Rgb.Parse(hex);
        LightHex.Text = rgb.ToHex();
        ColorWheel.CenterFill = BrushOf(rgb);
        ColorWheel.CenterText = rgb.ToHex();
        ColorWheel.SelectedIndex = _wheel.IndexOf(rgb);
        ColorWheel.Refresh();
    }

    private void SetSlotColor(Rgb c)
    {
        if (CurrentLighting() is not { } s || _colorSlot >= _colors.Count) return;
        _colors[_colorSlot].Hex = c.ToHex();
        s.Colors = _colors.Select(x => Rgb.Parse(x.Hex).ToHex()).ToList();
        SelectSlot(_colorSlot);
        Edited();
    }

    private void WheelClicked(int i) { if (i < _wheel.Count) SetSlotColor(_wheel[i]); }

    private void ColorSlot_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is ColorVm c) SelectSlot(_colors.IndexOf(c));
    }

    private readonly ObservableCollection<LightRowVm> _lightRows = [];
    private readonly LightRowVm _lightAll = new(new("All devices", "all")) { IsSelected = true };
    private string _lightSelKey = "all";
    private LightRowVm SelectedLightRow => _lightRows.FirstOrDefault(r => r.IsSelected) ?? _lightAll;
    private Target LightSelected => SelectedLightRow.Target;

    /// <summary>One row per device with LEDs, in Home's section order (Fans, Memory, AIO Cooler, others).</summary>
    private void RebuildLightRows()
    {
        _lightRows.Clear();
        foreach (var d in _devices.Where(d => d.LedCount > 0).OrderBy(d => d.GroupOrder))
            _lightRows.Add(new LightRowVm(new(d.Name, "device", d.Serial), d));
        var sel = _lightRows.FirstOrDefault(r => r.Key == _lightSelKey);
        _lightAll.IsSelected = sel is null;
        if (sel is not null) sel.IsSelected = true;
        _lightSelKey = sel?.Key ?? "all";
    }

    /// <summary>
    /// A preview section's sideways scroller: Shift + wheel scrolls it; the plain wheel goes on to the page so
    /// scrolling down past a section still works.
    /// </summary>
    private void PreviewRow_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        e.Handled = true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            return;
        }
        var parent = VisualTreeHelper.GetParent(sv) as UIElement;
        parent?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = sv });
    }

    private void LightRow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not LightRowVm row) return;
        _lightAll.IsSelected = row == _lightAll;
        foreach (var r in _lightRows) r.IsSelected = r == row;
        _lightSelKey = row.Key;
        LoadLightingUi();
    }

    private static bool UsesColors(LightingEffect e) => e is not (LightingEffect.Off or LightingEffect.Rainbow or LightingEffect.RainbowWave);

    private static string LightSummary(LightingSettings l) => l.Effect switch
    {
        LightingEffect.Off => "Off",
        LightingEffect.Rainbow or LightingEffect.RainbowWave => DisplayNames.Of(l.Effect),
        LightingEffect.Temperature => $"Temperature · {(l.Source == SensorSource.CpuGpuMax ? "CPU/GPU" : DisplayNames.Of(l.Source))}",
        _ => $"{DisplayNames.Of(l.Effect)} · {l.Colors.Count} color{(l.Colors.Count == 1 ? "" : "s")}",
    };

    /// <summary>What each Lighting row says it's set to. Cheap enough to run on every snapshot.</summary>
    private void RenderLightRows()
    {
        var p = _app.ActiveProfile;
        int own = _lightRows.Count(r => p.LightingOverrides.ContainsKey(r.Key));
        _lightAll.Detail = LightSummary(p.Lighting) + (own > 0 ? $" · {own} with own lighting" : "");
        var swatchKey = UsesColors(p.Lighting.Effect) ? string.Join(",", p.Lighting.Colors) : "";
        if (swatchKey != _lightSwatchKey)
        {
            _lightSwatchKey = swatchKey;
            _lightAll.Swatches = swatchKey.Length == 0 ? [] : p.Lighting.Colors.Select(c => BrushOf(Rgb.Parse(c))).ToList();
        }
        foreach (var r in _lightRows)
        {
            bool has = p.LightingOverrides.TryGetValue(r.Key, out var o);
            // A renamed device still says what it is.
            var dev = r.Device!;
            var what = dev.Name != dev.ModelName ? dev.ModelName.Replace("iCUE LINK ", "") + " · " : "";
            r.Detail = $"{what}{dev.ChannelText} · {(has ? "own: " + LightSummary(o!) : "same as all devices")}";
            r.DetailBrush = has ? Theme.Cyan : Theme.Muted;
        }
    }

    private string _lightSwatchKey = "\0";

    private void LedCount_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loading) LedCountLabel.Text = $"LEDs on this port: {LedCountSlider.Value:0}";
    }

    // Saved when the drag or key press ends, so the device list isn't rebuilt on every step.
    private void LedCount_Commit(object sender, RoutedEventArgs e)
    {
        if (_loading || LightSelected is not { Kind: "device", Serial: { } id }) return;
        int n = (int)LedCountSlider.Value;
        if (_app.Settings.ArgbLedCounts.TryGetValue(id, out var old) && old == n) return;
        _app.Settings.ArgbLedCounts[id] = n;
        _app.SaveSettings();
    }

    private void LightOverride_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || LightSelected is not { Kind: "device", Serial: { } serial }) return;
        var p = _app.ActiveProfile;
        if (LightOverride.IsChecked == true)
        {
            var g = p.Lighting;
            p.LightingOverrides[serial] = new LightingSettings
            {
                Effect = g.Effect, Colors = [.. g.Colors], Speed = g.Speed, Brightness = g.Brightness,
                Source = g.Source, CustomSensorId = g.CustomSensorId, TempLow = g.TempLow, TempHigh = g.TempHigh,
            };
        }
        else p.LightingOverrides.Remove(serial);
        LoadLightingUi();
        Edited();
    }

    private void LightField_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || CurrentLighting() is not { } s) return;
        if (LightSource.SelectedItem is SensorSource src) s.Source = src;
        if (LightCustomSensor.SelectedItem is SensorOption o) s.CustomSensorId = o.Id;
        UpdateLightVisibility(s);
        Edited();
    }

    private void LightSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || CurrentLighting() is not { } s) return;
        s.Speed = (int)LightSpeed.Value;
        s.Brightness = (int)LightBrightness.Value;
        s.TempLow = LightTempLow.Value;
        s.TempHigh = Math.Max(LightTempHigh.Value, s.TempLow + 1);
        UpdateLightReadouts(s);
        Edited();
    }

    private void AddColor_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentLighting() is not { } s || _colors.Count >= 8) return;
        _colors.Add(new ColorVm(_colors.Count % 2 == 0 ? "#2EC5FF" : "#FF2E88"));
        s.Colors = _colors.Select(x => x.Hex).ToList();
        SelectSlot(_colors.Count - 1);
        Edited();
    }

    private void RemoveColor_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentLighting() is not { } s || _colors.Count <= 1 || _colorSlot >= _colors.Count) return;
        _colors.RemoveAt(_colorSlot);
        s.Colors = _colors.Select(x => x.Hex).ToList();
        SelectSlot(Math.Min(_colorSlot, _colors.Count - 1));
        Edited();
    }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentLighting() is null || _colorSlot >= _colors.Count) return;
        var rgb = Rgb.Parse(_colors[_colorSlot].Hex);
        using var dlg = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(rgb.R, rgb.G, rgb.B) };
        if (dlg.ShowDialog() == Forms.DialogResult.OK) SetSlotColor(new Rgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
    }

    private void ColorHex_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading || _colorSlot >= _colors.Count) return;
        var rgb = Rgb.Parse(LightHex.Text.StartsWith('#') ? LightHex.Text : "#" + LightHex.Text);
        if (rgb.ToHex() != Rgb.Parse(_colors[_colorSlot].Hex).ToHex()) SetSlotColor(rgb);
    }

    private void ColorHex_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ColorHex_LostFocus(sender, e);
    }

    // ================================================================= PSU

    private void LoadPsuUi()
    {
        _loading = true;
        var s = _app.ActiveProfile.Psu;
        PsuModeHw.IsChecked = s.FanMode == PsuFanMode.Hardware;
        PsuModeFixed.IsChecked = s.FanMode == PsuFanMode.Fixed;
        PsuModeCurve.IsChecked = s.FanMode == PsuFanMode.Curve;
        PsuFixed.Value = s.FixedDuty;
        PsuFixedLabel.Text = $"Fixed speed: {s.FixedDuty}%";
        PsuCurveSource.SelectedItem = s.Curve.Source;
        PsuCurve.Settings = s.Curve;
        bool curve = s.FanMode == PsuFanMode.Curve;
        PsuFixedPanel.Visibility = s.FanMode == PsuFanMode.Fixed ? Visibility.Visible : Visibility.Collapsed;
        PsuCurvePanel.Visibility = curve ? Visibility.Visible : Visibility.Collapsed;
        // The curve only matters in Curve mode; otherwise the fan card takes the whole row.
        PsuCurveCard.Visibility = curve ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(PsuFanCard, curve ? 1 : 2);
        _loading = false;
        if (_snap is { } snap) RenderPsuFan(snap);
    }

    private void PsuMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _app.ActiveProfile.Psu.FanMode = sender == PsuModeFixed ? PsuFanMode.Fixed : sender == PsuModeCurve ? PsuFanMode.Curve : PsuFanMode.Hardware;
        LoadPsuUi();
        Edited();
    }

    private void PsuField_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (PsuCurveSource.SelectedItem is SensorSource src) _app.ActiveProfile.Psu.Curve.Source = src;
        Edited();
    }

    private void PsuFixed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _app.ActiveProfile.Psu.FixedDuty = (int)PsuFixed.Value;
        PsuFixedLabel.Text = $"Fixed speed: {(int)PsuFixed.Value}%";
        Edited();
    }

    // ================================================================= settings

    private void LoadSettingsUi()
    {
        _loading = true;
        var s = _app.Settings;
        // The installer can create the startup task too, so reflect what's actually registered.
        s.StartWithWindows = StartupTaskExists();
        SetStartup.IsChecked = s.StartWithWindows;
        SetMinimized.IsChecked = s.StartMinimized;
        SetDemo.IsChecked = s.DemoMode;
        SetCoreLighting.IsChecked = s.CommanderCoreLighting;
        SetRgbMemory.IsChecked = s.RgbMemory;
        SetCheckUpdates.IsChecked = s.CheckForUpdates;
        LcdModeBox.SelectedItem = s.LcdMode;
        LcdRotationBox.SelectedIndex = Math.Clamp(s.LcdRotation, 0, 3);
        LcdBrightness.Value = s.LcdBrightness;
        LcdBrightnessLabel.Text = $"Brightness: {s.LcdBrightness}%";
        SetAutoUpdate.IsChecked = s.AutoInstallUpdates;
        SetCritical.Value = s.CriticalCoolantC;
        SetCriticalLabel.Text = $"Critical coolant temperature: {s.CriticalCoolantC:0} °C";
        SetCurrency.Text = s.EnergyCurrency;
        SetPrice.Text = s.EnergyPricePerKwh.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture);
        _loading = false;
    }

    private void SetEnergyPrice_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SetEnergyPrice_Commit(sender, e);
    }

    private void SetEnergyPrice_Commit(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = _app.Settings;
        // Accept "0.15" or "0,15" whatever the regional settings.
        var text = SetPrice.Text.Trim().Replace(',', '.');
        double price = double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 && v < 100
            ? v : s.EnergyPricePerKwh;
        var currency = SetCurrency.Text.Trim();
        SetPrice.Text = price.ToString("0.####", System.Globalization.CultureInfo.CurrentCulture);
        if (price == s.EnergyPricePerKwh && currency == s.EnergyCurrency) return;
        s.EnergyPricePerKwh = price;
        s.EnergyCurrency = currency;
        _app.SaveSettings();
        RenderEnergy();
    }

    private void SetGeneric_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.StartMinimized = SetMinimized.IsChecked == true;
        _app.Settings.DemoMode = SetDemo.IsChecked == true;
        _app.Settings.CommanderCoreLighting = SetCoreLighting.IsChecked == true;
        _app.Settings.RgbMemory = SetRgbMemory.IsChecked == true;
        _app.Settings.CheckForUpdates = SetCheckUpdates.IsChecked == true;
        _app.Settings.AutoInstallUpdates = SetAutoUpdate.IsChecked == true;
        _app.SaveSettings();
    }

    private void SetCritical_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading) return;
        _app.Settings.CriticalCoolantC = SetCritical.Value;
        SetCriticalLabel.Text = $"Critical coolant temperature: {SetCritical.Value:0} °C";
        _app.SaveSettings();
    }

    private static bool StartupTaskExists()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var proc = Process.Start(psi)!;
            proc.WaitForExit(5000);
            return proc.ExitCode == 0;
        }
        catch { return false; }
    }

    private void SetStartup_Click(object sender, RoutedEventArgs e)
    {
        bool enable = SetStartup.IsChecked == true;
        var exe = Environment.ProcessPath!;
        var args = enable
            ? $"/Create /F /TN \"{TaskName}\" /SC ONLOGON /RL HIGHEST /TR \"\\\"{exe}\\\" --minimized\""
            : $"/Delete /F /TN \"{TaskName}\"";
        var psi = new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true };
        using var proc = Process.Start(psi)!;
        proc.WaitForExit(10000);
        if (proc.ExitCode != 0 && enable)
        {
            MessageBox.Show("Couldn't create the startup task:\n" + proc.StandardError.ReadToEnd(), "LinkControl");
            SetStartup.IsChecked = false;
            return;
        }
        _app.Settings.StartWithWindows = enable;
        _app.SaveSettings();
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => _app.ExitApp();

    // ================================================================= common

    private void Edited()
    {
        if (_loading) return;
        // Push to the engine immediately for live feedback; debounce the disk write.
        _app.Engine.ApplyProfile(_app.ActiveProfile);
        _saveTimer.Stop();
        _saveTimer.Start();
    }
    // ---------------------------------------------------------------- renaming devices (Home)

    private void RenameDevice_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RenameableVm vm) return;
        vm.EditText = vm.Name;
        vm.IsEditing = true;
    }

    private void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox box && box.IsVisible)
            Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RenameableVm vm) return;
        if (e.Key == Key.Enter) { CommitRename(vm); e.Handled = true; }
        else if (e.Key == Key.Escape) { vm.IsEditing = false; Keyboard.ClearFocus(); e.Handled = true; }
    }

    private void RenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RenameableVm { IsEditing: true } vm) CommitRename(vm);
    }

    private void CommitRename(RenameableVm vm)
    {
        vm.IsEditing = false;
        Keyboard.ClearFocus();   // don't let focus land on (and scroll to) the list
        var name = vm.EditText.Trim();
        bool reset = name.Length == 0 || name == vm.ModelName;   // back to the device's own name
        var names = _app.Settings.DeviceNames;
        var current = names.GetValueOrDefault(vm.NameKey);
        if (reset ? current is null : current == name) return;
        if (reset) names.Remove(vm.NameKey); else names[vm.NameKey] = name;
        vm.Name = reset ? vm.ModelName : name;   // shown at once; the engine confirms on its next update
        _app.SaveSettings();
    }
}


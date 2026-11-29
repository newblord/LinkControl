using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using LinkControl.App.Controls;
using LinkControl.Core.Devices.Link;
using LinkControl.Core.Engine;
using LinkControl.Core.Lighting;

namespace LinkControl.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }
    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A Home screen row the user can rename: the name, plus the inline edit box state.</summary>
public abstract class RenameableVm : Observable
{
    private string _name = "";
    private string _editText = "";
    private bool _isEditing;

    /// <summary>Key in <c>AppSettings.DeviceNames</c>.</summary>
    public string NameKey { get; protected init; } = "";
    /// <summary>The name the device reports; renaming back to it (or to blank) removes the custom name.</summary>
    public string ModelName { get; protected set; } = "";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string EditText { get => _editText; set => Set(ref _editText, value); }
    public bool IsEditing
    {
        get => _isEditing;
        set { Set(ref _isEditing, value); Raise(nameof(NameVisibility)); Raise(nameof(EditVisibility)); }
    }
    public Visibility NameVisibility => IsEditing ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EditVisibility => IsEditing ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>The power supply row (its readings are set directly on the row's controls).</summary>
public sealed class PsuRowVm : RenameableVm
{
    public PsuRowVm() => NameKey = LinkControl.Core.Profiles.AppSettings.PsuNameKey;
    public void Update(string name, string model) { ModelName = model; if (!IsEditing) Name = name; }
}

public sealed class DeviceVm : RenameableVm
{
    private string _rpm = "–", _temp = "–", _duty = "";
    private double _dutyValue;
    private Visibility _tempVisibility = Visibility.Visible;
    private IReadOnlyList<Brush> _leds = [];

    public DeviceVm(DeviceState s)
    {
        Channel = s.Channel;
        Serial = s.Serial;
        Name = s.Name;
        NameKey = s.Serial;
        ModelName = s.Model;
        Kind = s.Kind;
        LedCount = s.LedCount;
        HasSpeed = s.Kind is LinkKind.Fan or LinkKind.AioPump or LinkKind.Pump;
        IsPump = s.Kind is LinkKind.AioPump or LinkKind.Pump;
        bool link = s.Parent == "iCUE LINK";
        ShortName = link ? s.Name.Replace("iCUE LINK ", "") : s.Name;
        ChannelText = link ? $"Channel {s.Channel}" : s.Parent;
        Sub = link ? $"Channel {s.Channel} · {s.LedCount} LEDs · {s.Serial}"
            : s.Kind is LinkKind.LedStrip or LinkKind.Memory ? $"{s.Parent} · {s.LedCount} LEDs" : s.Parent;
        // A renamed device still says what it is.
        if (s.IsRenamed) Sub = $"{(link ? s.Model.Replace("iCUE LINK ", "") : s.Model)} · {Sub}";
        RingBrush = IsPump ? Theme.Green : Theme.Cyan;
        (Group, GroupOrder) = s.Kind switch
        {
            LinkKind.Fan => ("Fans", 0),
            LinkKind.Memory => ("Memory", 1),
            LinkKind.AioPump => ("AIO Cooler", 2),
            _ => ("Other devices", 9),
        };
        SpeedVisibility = HasSpeed ? Visibility.Visible : Visibility.Hidden;
        Update(s);
    }

    public byte Channel { get; }
    public string Serial { get; }
    public string ShortName { get; }
    public string ChannelText { get; }
    public LinkKind Kind { get; }
    public int LedCount { get; }
    public bool HasSpeed { get; }
    public bool IsPump { get; }
    public string Sub { get; }
    /// <summary>Home screen section: Fans, Memory, AIO Cooler, or Other devices (listed after the power supply).</summary>
    public string Group { get; }
    public int GroupOrder { get; }
    public bool IsOther => GroupOrder == 9;
    public Visibility SpeedVisibility { get; }
    public Brush RingBrush { get; }
    public int? RpmValue { get; private set; }
    public string Rpm { get => _rpm; private set => Set(ref _rpm, value); }
    public string Temp { get => _temp; private set => Set(ref _temp, value); }
    public string Duty { get => _duty; private set => Set(ref _duty, value); }
    public double DutyValue { get => _dutyValue; private set => Set(ref _dutyValue, value); }
    /// <summary>Hidden for devices without a temperature sensor (e.g. RX / LX fans); the column keeps its width so rows stay aligned.</summary>
    public Visibility TempVisibility { get => _tempVisibility; private set => Set(ref _tempVisibility, value); }
    public IReadOnlyList<Brush> Leds { get => _leds; private set => Set(ref _leds, value); }

    public void Update(DeviceState s)
    {
        RpmValue = s.Rpm;
        Rpm = s.Rpm is { } r ? $"{r:N0} rpm" : "–";
        Temp = s.TempC is { } t ? $"{t:0.0} °C" : "–";
        TempVisibility = s.HasTempSensor ? Visibility.Visible : Visibility.Hidden;
        Duty = HasSpeed ? $"{s.Duty}%" : "–";
        DutyValue = HasSpeed ? s.Duty : 0;
        Leds = s.Colors.Select(ToBrush).ToList();
    }

    private static readonly Dictionary<int, Brush> Cache = [];
    private static Brush ToBrush(Rgb c)
    {
        // Lift very dark colours a little so "off" LEDs are still visible as dots.
        int key = c.R << 16 | c.G << 8 | c.B;
        if (Cache.TryGetValue(key, out var b)) return b;
        var brush = new SolidColorBrush(Color.FromRgb(Math.Max(c.R, (byte)30), Math.Max(c.G, (byte)40), Math.Max(c.B, (byte)50)));
        brush.Freeze();
        if (Cache.Count < 20000) Cache[key] = brush;
        return brush;
    }
}

/// <summary>
/// A row in the Cooling screen's list: either a group ("All fans" / "All pumps", whose settings every device
/// without its own uses) or one fan or pump.
/// </summary>
public sealed class CoolRowVm : RenameableVm
{
    private string _detail = "", _duty = "", _rpm = "";
    private Brush _detailBrush = Theme.Muted;
    private bool _selected;

    /// <param name="model">The device's own name, for a device row (renaming back to it, or to blank, resets).</param>
    public CoolRowVm(Target target, string section, string title, string? channel = null, string? model = null)
    {
        Target = target;
        Section = section;
        Name = title;
        NameKey = target.Serial ?? "";
        ModelName = model ?? title;
        Channel = channel;
    }

    public Target Target { get; }
    public string Section { get; }
    public string? Channel { get; }
    public bool IsGroup => Target.Kind != "device";
    public Thickness Indent => IsGroup ? new Thickness(0) : new Thickness(14, 0, 0, 0);
    public string Title => Name;
    /// <summary>Only devices can be renamed, not the "All fans" / "All pumps" rows.</summary>
    public Visibility RenameVisibility => IsGroup ? Visibility.Collapsed : Visibility.Visible;
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    /// <summary>Accent when a device has its own settings, so they stand out from ones following the group.</summary>
    public Brush DetailBrush { get => _detailBrush; set => Set(ref _detailBrush, value); }
    public string Duty { get => _duty; set => Set(ref _duty, value); }
    public string Rpm { get => _rpm; set => Set(ref _rpm, value); }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

/// <summary>
/// A Lighting screen row: "All devices" (the shared lighting every device without its own uses) or one device.
/// The same objects back the list on the left and the device preview tiles.
/// </summary>
public sealed class LightRowVm : Observable
{
    private string _detail = "";
    private Brush _detailBrush = Theme.Muted;
    private IReadOnlyList<Brush> _swatches = [];
    private bool _selected;

    public LightRowVm(Target target, DeviceVm? device = null)
    {
        Target = target;
        Device = device;
        if (device is null) return;
        (PreviewWidth, PreviewHeight) = device.Kind switch
        {
            LinkKind.Fan or LinkKind.AioPump or LinkKind.Pump => (104.0, 104.0),
            LinkKind.Memory => (44.0, 120.0),
            _ => (130.0, Math.Clamp(16.0 * Math.Ceiling(device.LedCount / 12.0) + 14, 30, 120)),
        };
    }

    public Target Target { get; }
    public DeviceVm? Device { get; }
    public string Key => Device?.Serial ?? "all";
    public bool IsGroup => Device is null;
    public string Section => Device?.Group ?? "";
    public int SectionOrder => Device?.GroupOrder ?? -1;
    public string Title => Device?.Name ?? "All devices";
    public Visibility GroupVisibility => IsGroup ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DeviceVisibility => IsGroup ? Visibility.Collapsed : Visibility.Visible;
    public double PreviewWidth { get; } = 104;
    public double PreviewHeight { get; } = 104;
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    /// <summary>Accent when a device has its own lighting.</summary>
    public Brush DetailBrush { get => _detailBrush; set => Set(ref _detailBrush, value); }
    /// <summary>The group row's colours (in place of a device's live LEDs).</summary>
    public IReadOnlyList<Brush> Swatches { get => _swatches; set => Set(ref _swatches, value); }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

public sealed class ColorVm : Observable
{
    private string _hex;
    private bool _selected;

    public ColorVm(string hex) { _hex = hex; }

    public string Hex
    {
        get => _hex;
        set { Set(ref _hex, value); Raise(nameof(Brush)); }
    }

    public bool IsSelected
    {
        get => _selected;
        set { Set(ref _selected, value); Raise(nameof(SelectedVisibility)); }
    }

    public Visibility SelectedVisibility => _selected ? Visibility.Visible : Visibility.Collapsed;

    public Brush Brush
    {
        get
        {
            var c = Rgb.Parse(_hex);
            var b = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            b.Freeze();
            return b;
        }
    }
}

public sealed class SensorRowVm : Observable
{
    private string _value = "", _min = "", _max = "";
    private bool _pinned;
    private Visibility _visibility = Visibility.Visible;

    public SensorRowVm(string id, string name, string kind, string group)
    {
        Id = id;
        Name = name;
        Kind = kind;
        Group = group;
        KindBrush = kind switch
        {
            "Temperature" => Theme.Cyan,
            "Power" or "Energy" => Theme.Amber,
            "Load" or "Control" or "Level" => Theme.Green,
            "Fan" => Theme.Cyan,
            _ => Theme.Muted,
        };
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    /// <summary>The device it belongs to (shown in the Pinned section).</summary>
    public string Group { get; }
    public Brush KindBrush { get; }
    public string Value { get => _value; private set => Set(ref _value, value); }
    public string Min { get => _min; private set => Set(ref _min, value); }
    public string Max { get => _max; private set => Set(ref _max, value); }
    /// <summary>
    /// Hasn't changed since LinkControl started (its min and max are the same): idle fan headers, unused
    /// inputs, or readings the sensor library can't decode for this chip. Hidden unless "Show all" is on.
    /// </summary>
    public bool IsStatic { get; private set; }

    public bool IsPinned
    {
        get => _pinned;
        set { Set(ref _pinned, value); Raise(nameof(PinGlyph)); Raise(nameof(PinBrush)); Raise(nameof(PinTip)); }
    }
    public string PinGlyph => _pinned ? "\uE735" : "\uE734";
    public Brush PinBrush => _pinned ? Theme.Amber : Theme.Muted;
    public string PinTip => _pinned ? "Unpin" : "Pin to the top";
    public Visibility Visibility { get => _visibility; set => Set(ref _visibility, value); }

    public void Update(double value, double? min, double? max)
    {
        Value = Format(Kind, value);
        Min = min is { } a ? Format(Kind, a) : "";
        Max = max is { } b ? Format(Kind, b) : "";
        IsStatic = min is { } lo && max is { } hi && Math.Abs(hi - lo) < 1e-6;
    }

    public static string Format(string kind, double v) => kind switch
    {
        "Temperature" => $"{v:0.0} °C",
        "Load" or "Control" or "Level" or "Humidity" => $"{v:0.0} %",
        "Clock" => $"{v:N0} MHz",
        "Power" => $"{v:0.0} W",
        "Voltage" => $"{v:0.000} V",
        "Current" => $"{v:0.00} A",
        "Fan" => $"{v:N0} rpm",
        "Flow" => $"{v:0.0} L/h",
        "Data" => $"{v:0.0} GB",
        "SmallData" => $"{v:N0} MB",
        "Throughput" => v >= 1_048_576 ? $"{v / 1_048_576:0.0} MB/s" : $"{v / 1024:0.0} KB/s",
        "Frequency" => $"{v:N0} Hz",
        "Factor" => $"{v:0.00}",
        "TimeSpan" => TimeSpan.FromSeconds(v).ToString(@"d\.hh\:mm"),
        "Energy" => $"{v:N0} mWh",
        _ => $"{v:0.##}",
    };
}

/// <summary>One device's sensors on the System screen; click the heading to open or close it.</summary>
public sealed class SensorGroupVm(string title, string type, bool expanded) : Observable
{
    private bool _expanded = expanded;
    private string _count = "", _headline = "";
    private Visibility _visibility = Visibility.Visible, _rowsVisibility = Visibility.Visible;

    public string Title { get; } = title;
    public string Type { get; } = type;
    public System.Collections.ObjectModel.ObservableCollection<SensorRowVm> Rows { get; } = [];
    public bool IsExpanded
    {
        get => _expanded;
        set { Set(ref _expanded, value); Raise(nameof(Chevron)); }
    }
    public string Chevron => _expanded ? "\uE70D" : "\uE76C";
    /// <summary>"12 sensors", or "4 of 12" while a filter hides some.</summary>
    public string CountText { get => _count; set => Set(ref _count, value); }
    public Visibility Visibility { get => _visibility; set => Set(ref _visibility, value); }
    /// <summary>A memory stick (shown inside the Memory card rather than as a card of its own).</summary>
    public bool IsModule => Type == "Memory";
    /// <summary>A memory stick's temperature, shown on its line in the Memory card.</summary>
    public string Headline { get => _headline; set => Set(ref _headline, value); }
    public Visibility RowsVisibility { get => _rowsVisibility; set => Set(ref _rowsVisibility, value); }
}

public sealed record Target(string Label, string Kind, string? Serial = null, bool IsPump = false)
{
    public override string ToString() => Label;
}

public sealed record SensorOption(string Id, string Label);

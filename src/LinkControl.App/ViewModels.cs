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

public sealed class DeviceVm : Observable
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
        Kind = s.Kind;
        LedCount = s.LedCount;
        HasSpeed = s.Kind is LinkKind.Fan or LinkKind.AioPump or LinkKind.Pump;
        IsPump = s.Kind is LinkKind.AioPump or LinkKind.Pump;
        bool link = s.Parent == "iCUE LINK";
        ShortName = link ? s.Name.Replace("iCUE LINK ", "") : s.Name;
        ChannelText = link ? $"Channel {s.Channel}" : s.Parent;
        Sub = link ? $"Channel {s.Channel} · {s.LedCount} LEDs · {s.Serial}"
            : s.Kind is LinkKind.LedStrip or LinkKind.Memory ? $"{s.Parent} · {s.LedCount} LEDs" : s.Parent;
        RingBrush = IsPump ? Theme.Green : Theme.Cyan;
        Update(s);
    }

    public byte Channel { get; }
    public string Serial { get; }
    public string Name { get; }
    public string ShortName { get; }
    public string ChannelText { get; }
    public LinkKind Kind { get; }
    public int LedCount { get; }
    public bool HasSpeed { get; }
    public bool IsPump { get; }
    public string Sub { get; }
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

    public SensorRowVm(string id, string name, string kind)
    {
        Id = id;
        Name = name;
        Kind = kind;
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
    public Brush KindBrush { get; }
    public string Value { get => _value; private set => Set(ref _value, value); }
    public string Min { get => _min; private set => Set(ref _min, value); }
    public string Max { get => _max; private set => Set(ref _max, value); }

    public void Update(double value, double? min, double? max)
    {
        Value = Format(Kind, value);
        Min = min is { } a ? Format(Kind, a) : "";
        Max = max is { } b ? Format(Kind, b) : "";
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

public sealed class SensorGroupVm(string title, string type)
{
    public string Title { get; } = title;
    public string Type { get; } = type;
    public System.Collections.ObjectModel.ObservableCollection<SensorRowVm> Rows { get; } = [];
}

public sealed record Target(string Label, string Kind, string? Serial = null, bool IsPump = false)
{
    public override string ToString() => Label;
}

public sealed record SensorOption(string Id, string Label);

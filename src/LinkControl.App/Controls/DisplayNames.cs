using System.Globalization;
using System.Windows.Data;
using LinkControl.Core.Profiles;

namespace LinkControl.App.Controls;

/// <summary>Human-readable names for enum values shown in pickers.</summary>
public static class DisplayNames
{
    public static string Of(LightingEffect e) => e switch
    {
        LightingEffect.Off => "Off",
        LightingEffect.Static => "Static",
        LightingEffect.Breathing => "Breathing",
        LightingEffect.ColorShift => "Color shift",
        LightingEffect.Rainbow => "Rainbow",
        LightingEffect.RainbowWave => "Rainbow wave",
        LightingEffect.ColorWave => "Color wave",
        LightingEffect.Spinner => "Spinner",
        LightingEffect.Marquee => "Marquee",
        LightingEffect.Temperature => "Temperature",
        _ => e.ToString(),
    };

    public static string Of(SensorSource s) => s switch
    {
        SensorSource.Coolant => "Coolant",
        SensorSource.Cpu => "CPU",
        SensorSource.Gpu => "GPU",
        SensorSource.CpuGpuMax => "CPU or GPU (hotter of the two)",
        SensorSource.PsuTemp => "PSU temperature",
        SensorSource.Custom => "Custom sensor",
        _ => s.ToString(),
    };

    public static string Of(LcdMode m) => m switch
    {
        LcdMode.Coolant => "Liquid temperature",
        LcdMode.Cpu => "CPU temperature",
        LcdMode.Gpu => "GPU temperature",
        LcdMode.CpuGpu => "CPU and GPU temperature",
        LcdMode.Off => "Off",
        _ => m.ToString(),
    };

    public static string Of(object? value) => value switch
    {
        LcdMode m => Of(m),
        LightingEffect e => Of(e),
        SensorSource s => Of(s),
        null => "",
        _ => value.ToString() ?? "",
    };
}

/// <summary>Binds an enum value to its display name (used by the implicit item templates in App.xaml).</summary>
public sealed class DisplayNameConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => DisplayNames.Of(value);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

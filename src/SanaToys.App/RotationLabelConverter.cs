using System.Globalization;
using System.Windows.Data;
using US88.Core;

// WinForms is referenced for the tray icon, which makes this name ambiguous.
using Binding = System.Windows.Data.Binding;

namespace US88Control.App;

/// <summary>
/// Plain-language names for <see cref="PanelRotation"/>.
///
/// The enum's own names (Cw90, Deg180, Ccw270) are how the code talks about rotation;
/// they are not how anyone reads a settings row. A degree sign and a direction word say
/// the same thing without asking the reader to expand an abbreviation.
/// </summary>
public sealed class RotationLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is PanelRotation r ? Label(r) : value?.ToString() ?? "";

    public static string Label(PanelRotation rotation) => rotation switch
    {
        PanelRotation.None => "회전 없음",
        PanelRotation.Cw90 => "시계 90°",
        PanelRotation.Deg180 => "뒤집기 180°",
        PanelRotation.Ccw270 => "반시계 90°",
        _ => rotation.ToString(),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

using System.Globalization;
using System.Windows.Data;

// WinForms is referenced for the tray icon, which makes this name ambiguous.
using Binding = System.Windows.Data.Binding;

namespace US88Control.App;

/// <summary>
/// Upper-cases a value for display.
///
/// For the capture backends, whose names are acronyms: an enum member has to be written
/// <c>Dxgi</c>, but the thing itself is DXGI, and "Dxgi" in a dropdown looks like a typo.
/// </summary>
public sealed class UpperCaseConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString()?.ToUpperInvariant() ?? "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

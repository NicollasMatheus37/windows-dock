using System.Globalization;
using System.Windows.Data;

namespace WindowsDock;

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b ? !b : false;
}

/// <summary>true → Visible; false → Collapsed. Com ConverterParameter=Invert, o contrário.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool visible = value is true;
        if (parameter is "Invert")
            visible = !visible;
        return visible ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Texto/objeto não vazio → Visible; nulo ou vazio → Collapsed.</summary>
public sealed class NotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null || value is string { Length: 0 }
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Esconde da bandeja os ícones de rede, volume e bateria do Windows: o botão de
/// configurações rápidas da dock já os mostra.
/// </summary>
public sealed class SystemTrayIconVisibilityConverter : IValueConverter
{
    private static readonly HashSet<Guid> Replaced = new()
    {
        Guid.Parse(ManagedShell.WindowsTray.NotificationArea.NETWORK_GUID),
        Guid.Parse(ManagedShell.WindowsTray.NotificationArea.VOLUME_GUID),
        Guid.Parse(ManagedShell.WindowsTray.NotificationArea.POWER_GUID),
    };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Guid guid && Replaced.Contains(guid)
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

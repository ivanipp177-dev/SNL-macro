using System.Globalization;
using System.Windows.Data;

namespace MicroLab.App;

/// <summary>Привязывает группу радиокнопок к одному выбранному увеличению объектива.</summary>
public sealed class ObjectiveMagnificationConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        int.TryParse(parameter?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int magnification)
        && value is int selected && selected == magnification;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not true) return Binding.DoNothing;
        return int.TryParse(parameter?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int magnification)
            ? magnification
            : Binding.DoNothing;
    }
}

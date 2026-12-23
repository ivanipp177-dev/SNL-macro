using System.Globalization;
using System.Windows.Data;

namespace MicroLab.App;

/// <summary>Привязывает группу радиокнопок к одному выбранному увеличению объектива.</summary>
public sealed class ObjectiveMagnificationConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        double.TryParse(parameter?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double magnification)
        && value is double selected && Math.Abs(selected - magnification) < 1e-9;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not true) return Binding.DoNothing;
        return double.TryParse(parameter?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double magnification)
            ? magnification
            : Binding.DoNothing;
    }
}

using System.Globalization;

namespace MicroLab.App;

internal static class MeasurementUnitFormatter
{
    public static string Length(double micrometers, int significantDigits, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return RoundToSignificantDigits(micrometers, significantDigits) >= 1000
            ? $"{Format(micrometers / 1000, significantDigits, culture)} мм"
            : $"{Format(micrometers, significantDigits, culture)} мкм";
    }

    public static string Area(double squareMicrometers, int significantDigits, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return RoundToSignificantDigits(squareMicrometers, significantDigits) >= 1_000_000
            ? $"{Format(squareMicrometers / 1_000_000, significantDigits, culture)} мм²"
            : $"{Format(squareMicrometers, significantDigits, culture)} мкм²";
    }

    private static double RoundToSignificantDigits(double value, int significantDigits)
    {
        if (!double.IsFinite(value) || value <= 0) return 0;
        int digits = Math.Clamp(significantDigits, 2, 4);
        int exponent = (int)Math.Floor(Math.Log10(value));
        int decimalPlaces = digits - 1 - exponent;
        if (decimalPlaces < 0)
        {
            double unit = Math.Pow(10, -decimalPlaces);
            return Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit;
        }
        return Math.Round(value, Math.Clamp(decimalPlaces, 0, 15), MidpointRounding.AwayFromZero);
    }

    public static string Format(double value, int significantDigits, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (!double.IsFinite(value) || value <= 0) return "0";
        int digits = Math.Clamp(significantDigits, 2, 4);
        int exponent = (int)Math.Floor(Math.Log10(value));
        int decimalPlaces = digits - 1 - exponent;
        if (decimalPlaces < 0)
        {
            double unit = Math.Pow(10, -decimalPlaces);
            return (Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit).ToString("0", culture);
        }
        decimalPlaces = Math.Clamp(decimalPlaces, 0, 15);
        double rounded = Math.Round(value, decimalPlaces, MidpointRounding.AwayFromZero);
        if (rounded >= Math.Pow(10, exponent + 1))
        {
            exponent++;
            decimalPlaces = digits - 1 - exponent;
            if (decimalPlaces < 0)
            {
                double unit = Math.Pow(10, -decimalPlaces);
                return (Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit).ToString("0", culture);
            }
            decimalPlaces = Math.Clamp(decimalPlaces, 0, 15);
            rounded = Math.Round(value, decimalPlaces, MidpointRounding.AwayFromZero);
        }
        string format = decimalPlaces == 0 ? "0" : "0." + new string('0', decimalPlaces);
        return rounded.ToString(format, culture);
    }
}

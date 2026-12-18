namespace MicroLab.App;

/// <summary>Та же шкала, что у ползунка экспозиции на левой панели.</summary>
public static class CameraExposureScale
{
    public static double ToExposure(double sliderValue, double minMs, double maxMs)
    {
        minMs = Math.Max(minMs, 0.001);
        if (maxMs <= minMs) return minMs;
        double position = Math.Clamp(sliderValue / 100.0, 0, 1);
        double pivot = Math.Clamp(30, minMs, maxMs);
        if (pivot <= minMs || pivot >= maxMs)
            return Math.Exp(Math.Log(minMs) + position * (Math.Log(maxMs) - Math.Log(minMs)));

        double logMin = Math.Log(minMs);
        double logPivot = Math.Log(pivot);
        double logMax = Math.Log(maxMs);
        return position <= 0.5
            ? Math.Exp(logMin + position * 2 * (logPivot - logMin))
            : Math.Exp(logPivot + (position - 0.5) * 2 * (logMax - logPivot));
    }

    public static double ToSlider(double exposureMs, double minMs, double maxMs)
    {
        minMs = Math.Max(minMs, 0.001);
        if (maxMs <= minMs) return 0;
        double exposure = Math.Clamp(exposureMs, minMs, maxMs);
        double pivot = Math.Clamp(30, minMs, maxMs);
        if (pivot <= minMs || pivot >= maxMs)
            return 100 * (Math.Log(exposure) - Math.Log(minMs)) / (Math.Log(maxMs) - Math.Log(minMs));

        if (exposure <= pivot)
            return 50 * (Math.Log(exposure) - Math.Log(minMs)) / (Math.Log(pivot) - Math.Log(minMs));
        return 50 + 50 * (Math.Log(exposure) - Math.Log(pivot)) / (Math.Log(maxMs) - Math.Log(pivot));
    }

    public static double RoundToOneSignificantDigit(double value)
    {
        if (!double.IsFinite(value) || value <= 0) return 0;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        return Math.Round(value / magnitude, MidpointRounding.AwayFromZero) * magnitude;
    }

    public static string Format(double milliseconds)
    {
        double rounded = RoundToOneSignificantDigit(milliseconds);
        if (rounded <= 0) return "0";
        int exponent = (int)Math.Floor(Math.Log10(rounded));
        int decimals = Math.Max(0, -exponent);
        string format = decimals == 0 ? "0" : "0." + new string('0', decimals);
        return rounded.ToString(format, System.Globalization.CultureInfo.CurrentCulture);
    }
}

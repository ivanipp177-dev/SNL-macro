using MicroLab.Core;

namespace MicroLab.Imaging;

/// <summary>Кадр брекетинга с фиксированной выдержкой и заданным аналоговым усилением.</summary>
public sealed record HdrExposureFrame(
    int Width,
    int Height,
    PixelFormat Format,
    int Stride,
    int GainPercent,
    uint ExposureTimeUs,
    byte[] Pixels);

public sealed record HdrFusionResult(
    int Width,
    int Height,
    PixelFormat Format,
    int Stride,
    byte[] Pixels,
    IReadOnlyList<int> GainLevels,
    IReadOnlyList<uint> ExposureTimesUs);

/// <summary>
/// Сливает кадры с различными выдержкой и/или усилением: веса предпочитают хорошо экспонированные
/// отсчёты, значения приводятся к экспозиции среднего кадра и тонально сжимаются в 8-битный диапазон.
/// </summary>
public static class HdrExposureFusion
{
    private const double WellExposedCenter = 0.46;
    private const double WellExposedSigma = 0.24;
    private const double ToneExposure = 1.25;

    public static HdrFusionResult Merge(IReadOnlyList<HdrExposureFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count < 2) throw new ArgumentException("Для HDR нужны как минимум два кадра.", nameof(frames));
        HdrExposureFrame first = frames[0];
        if (first.Width <= 0 || first.Height <= 0 || first.GainPercent <= 0 || first.ExposureTimeUs == 0)
            throw new ArgumentException("Размер кадра и усиление должны быть положительными.", nameof(frames));
        int bytesPerPixel = first.Format.BytesPerPixel();
        foreach (HdrExposureFrame frame in frames)
        {
            if (frame.Width != first.Width || frame.Height != first.Height || frame.Format != first.Format ||
                frame.GainPercent <= 0 || frame.ExposureTimeUs == 0 || frame.Stride < first.Width * bytesPerPixel ||
                frame.Pixels.Length < frame.Stride * frame.Height)
                throw new ArgumentException("HDR-кадры должны иметь одинаковый размер/формат и корректные буферы.", nameof(frames));
        }

        HdrExposureFrame baseline = frames[frames.Count / 2];
        double baselineExposureProduct = (double)baseline.GainPercent * baseline.ExposureTimeUs;
        int outputStride = checked(first.Width * bytesPerPixel);
        byte[] output = new byte[checked(outputStride * first.Height)];
        int colorChannels = first.Format == PixelFormat.Gray8 ? 1 : 3;
        for (int y = 0; y < first.Height; y++)
        for (int x = 0; x < first.Width; x++)
        {
            double blueAccum = 0, greenAccum = 0, redAccum = 0;
            double totalWeight = 0;
            foreach (HdrExposureFrame frame in frames)
            {
                int offset = y * frame.Stride + x * bytesPerPixel;
                double b = ToLinear(frame.Pixels[offset] / 255.0);
                double g = colorChannels == 1 ? b : ToLinear(frame.Pixels[offset + 1] / 255.0);
                double r = colorChannels == 1 ? b : ToLinear(frame.Pixels[offset + 2] / 255.0);
                double luminance = colorChannels == 1 ? b : 0.0722 * b + 0.7152 * g + 0.2126 * r;
                double normalized = (luminance - WellExposedCenter) / WellExposedSigma;
                double weight = Math.Max(0.015, Math.Exp(-0.5 * normalized * normalized));
                double exposureScale = baselineExposureProduct /
                    ((double)frame.GainPercent * frame.ExposureTimeUs);
                blueAccum += b * exposureScale * weight;
                if (colorChannels > 1)
                {
                    greenAccum += g * exposureScale * weight;
                    redAccum += r * exposureScale * weight;
                }
                totalWeight += weight;
            }

            int outputOffset = y * outputStride + x * bytesPerPixel;
            double blue = totalWeight > 0 ? blueAccum / totalWeight : 0;
            output[outputOffset] = ToSrgbByte(ToneExposure * blue / (1 + ToneExposure * blue));
            if (colorChannels > 1)
            {
                double green = totalWeight > 0 ? greenAccum / totalWeight : 0;
                double red = totalWeight > 0 ? redAccum / totalWeight : 0;
                output[outputOffset + 1] = ToSrgbByte(ToneExposure * green / (1 + ToneExposure * green));
                output[outputOffset + 2] = ToSrgbByte(ToneExposure * red / (1 + ToneExposure * red));
            }
            if (bytesPerPixel == 4) output[outputOffset + 3] = 255;
        }

        return new HdrFusionResult(first.Width, first.Height, first.Format, outputStride, output,
            frames.Select(frame => frame.GainPercent).ToArray(),
            frames.Select(frame => frame.ExposureTimeUs).ToArray());
    }

    private static double ToLinear(double value) => value <= 0.04045
        ? value / 12.92
        : Math.Pow((value + 0.055) / 1.055, 2.4);

    private static byte ToSrgbByte(double linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        double srgb = linear <= 0.0031308
            ? linear * 12.92
            : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp(Math.Round(srgb * 255, MidpointRounding.AwayFromZero), 0, 255);
    }
}

using MicroLab.Core;

namespace MicroLab.Imaging;

/// <summary>Экспериментальное слияние базового и короткого кадра по формуле (Ia + X·Ib)·K.</summary>
public static class HdrHighlightFusion
{
    public const double DefaultK = 0.40;
    public const double DefaultX = 2.0;
    public const double MinimumKRatio = 0.90;
    public const double KReductionStartOutput = 180;
    public const double KReductionFullOutput = 255;

    public static HdrFusionResult Merge(HdrExposureFrame baseExposure, HdrExposureFrame shortExposure,
        double k = DefaultK, double x = DefaultX)
    {
        ArgumentNullException.ThrowIfNull(baseExposure);
        ArgumentNullException.ThrowIfNull(shortExposure);
        Validate(baseExposure, shortExposure);
        if (!double.IsFinite(k) || k is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(k), "K должен быть в диапазоне 0–1.");
        if (!double.IsFinite(x) || x is < 0 or > 10)
            throw new ArgumentOutOfRangeException(nameof(x), "X должен быть в диапазоне 0–10.");

        int bytesPerPixel = baseExposure.Format.BytesPerPixel();
        int channels = baseExposure.Format == PixelFormat.Gray8 ? 1 : 3;
        int outputStride = checked(baseExposure.Width * bytesPerPixel);
        byte[] output = new byte[checked(outputStride * baseExposure.Height)];

        for (int y = 0; y < baseExposure.Height; y++)
        for (int xPixel = 0; xPixel < baseExposure.Width; xPixel++)
        {
            int baseOffset = y * baseExposure.Stride + xPixel * bytesPerPixel;
            int shortOffset = y * shortExposure.Stride + xPixel * bytesPerPixel;
            int outputOffset = y * outputStride + xPixel * bytesPerPixel;
            double blueSum = baseExposure.Pixels[baseOffset] + x * shortExposure.Pixels[shortOffset];
            double greenSum = channels == 1 ? blueSum :
                baseExposure.Pixels[baseOffset + 1] + x * shortExposure.Pixels[shortOffset + 1];
            double redSum = channels == 1 ? blueSum :
                baseExposure.Pixels[baseOffset + 2] + x * shortExposure.Pixels[shortOffset + 2];
            double luminance = channels == 1 ? blueSum :
                0.0722 * blueSum + 0.7152 * greenSum + 0.2126 * redSum;
            double nominalOutputLuminance = luminance * k;
            double reduction = Math.Clamp(
                (nominalOutputLuminance - KReductionStartOutput) /
                (KReductionFullOutput - KReductionStartOutput), 0, 1);
            reduction = reduction * reduction * (3 - 2 * reduction);
            double effectiveK = k * (1 - (1 - MinimumKRatio) * reduction);

            output[outputOffset] = ScaleAndClamp(blueSum, effectiveK);
            if (channels > 1)
            {
                output[outputOffset + 1] = ScaleAndClamp(greenSum, effectiveK);
                output[outputOffset + 2] = ScaleAndClamp(redSum, effectiveK);
            }
            if (bytesPerPixel == 4) output[outputOffset + 3] = 255;
        }

        return new HdrFusionResult(baseExposure.Width, baseExposure.Height, baseExposure.Format,
            outputStride, output, [baseExposure.GainPercent, shortExposure.GainPercent],
            [baseExposure.ExposureTimeUs, shortExposure.ExposureTimeUs]);
    }

    private static byte ScaleAndClamp(double sum, double effectiveK) =>
        (byte)Math.Clamp((int)Math.Round(sum * effectiveK, MidpointRounding.AwayFromZero), 0, 255);

    private static void Validate(HdrExposureFrame baseExposure, HdrExposureFrame shortExposure)
    {
        int bytesPerPixel = baseExposure.Format.BytesPerPixel();
        foreach (HdrExposureFrame frame in new[] { baseExposure, shortExposure })
        {
            if (frame.Width <= 0 || frame.Height <= 0 || frame.Format != baseExposure.Format ||
                frame.Width != baseExposure.Width || frame.Height != baseExposure.Height ||
                frame.Stride < frame.Width * bytesPerPixel || frame.Pixels.Length < frame.Stride * frame.Height ||
                frame.ExposureTimeUs == 0 || frame.GainPercent <= 0)
                throw new ArgumentException("HDR-кадры должны иметь одинаковый размер/формат и корректные параметры.");
        }
    }
}

using System.Windows.Media;
using System.Windows.Media.Imaging;
using MicroLab.Core;
using CorePixelFormat = MicroLab.Core.PixelFormat;

namespace MicroLab.Wpf;

/// <summary>Параметры программной цветокоррекции предпросмотра.</summary>
public readonly record struct ColorAdjustment(
    double HueDegrees,
    double Saturation,
    double Brightness,
    double Contrast,
    double Gamma)
{
    public static ColorAdjustment Neutral => new(0, 100, 0, 100, 1);
    public bool IsNeutral => Math.Abs(HueDegrees) < 0.0001
        && Math.Abs(Saturation - 100) < 0.0001
        && Math.Abs(Brightness) < 0.0001
        && Math.Abs(Contrast - 100) < 0.0001
        && Math.Abs(Gamma - 1) < 0.0001;
}

/// <summary>Цветокоррекция для отображения; входные кадры и сохранённые файлы не меняет.</summary>
public static class ColorAdjustmentProcessor
{
    public static void Transform(
        byte[] source,
        byte[] destination,
        int width,
        int height,
        int stride,
        CorePixelFormat format,
        ColorAdjustment adjustment)
    {
        int length = checked(stride * height);
        if (source.Length < length || destination.Length < length)
            throw new ArgumentException("Размер буфера меньше размера изображения.");
        if (ReferenceEquals(source, destination))
            throw new ArgumentException("Буфер назначения должен отличаться от исходного.", nameof(destination));

        Buffer.BlockCopy(source, 0, destination, 0, length);
        var lookup = BuildLookup(adjustment);
        float angle = (float)(adjustment.HueDegrees * Math.PI / 180.0);
        float cos = MathF.Cos(angle);
        float sin = MathF.Sin(angle);
        float saturation = (float)(adjustment.Saturation / 100.0);
        int bytesPerPixel = format.BytesPerPixel();
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int offset = row + x * bytesPerPixel;
                if (format == CorePixelFormat.Gray8)
                {
                    destination[offset] = lookup[destination[offset]];
                    continue;
                }

                float blue = destination[offset] / 255f;
                float green = destination[offset + 1] / 255f;
                float red = destination[offset + 2] / 255f;

                // Вращаем цветность в пространстве YIQ, не меняя исходную яркость.
                float luminance = 0.299f * red + 0.587f * green + 0.114f * blue;
                float inPhase = 0.596f * red - 0.274f * green - 0.322f * blue;
                float quadrature = 0.211f * red - 0.523f * green + 0.312f * blue;
                float rotatedI = saturation * (inPhase * cos - quadrature * sin);
                float rotatedQ = saturation * (inPhase * sin + quadrature * cos);

                red = luminance + 0.956f * rotatedI + 0.621f * rotatedQ;
                green = luminance - 0.272f * rotatedI - 0.647f * rotatedQ;
                blue = luminance - 1.106f * rotatedI + 1.703f * rotatedQ;
                destination[offset] = lookup[ToByte(blue)];
                destination[offset + 1] = lookup[ToByte(green)];
                destination[offset + 2] = lookup[ToByte(red)];
            }
        }
    }

    public static BitmapSource TransformBitmapSource(BitmapSource source, ColorAdjustment adjustment)
    {
        if (adjustment.IsNeutral) return source;

        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        int stride = converted.PixelWidth * 4;
        var pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        var transformed = new byte[pixels.Length];
        Transform(pixels, transformed, converted.PixelWidth, converted.PixelHeight, stride,
            CorePixelFormat.Bgr32, adjustment);
        var result = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight,
            converted.DpiX, converted.DpiY, PixelFormats.Bgr32, null, transformed, stride);
        result.Freeze();
        return result;
    }

    private static byte[] BuildLookup(ColorAdjustment adjustment)
    {
        var lookup = new byte[256];
        float contrast = (float)(adjustment.Contrast / 100.0);
        float brightness = (float)(adjustment.Brightness / 100.0);
        float inverseGamma = 1f / (float)Math.Clamp(adjustment.Gamma, 0.1, 5.0);
        for (int i = 0; i < lookup.Length; i++)
        {
            float value = i / 255f;
            value = Math.Clamp((value - 0.5f) * contrast + 0.5f + brightness, 0, 1);
            value = MathF.Pow(value, inverseGamma);
            lookup[i] = (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);
        }
        return lookup;
    }

    private static byte ToByte(float value) =>
        (byte)Math.Clamp((int)MathF.Round(Math.Clamp(value, 0, 1) * 255f), 0, 255);
}

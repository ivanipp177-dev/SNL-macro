using System.Buffers;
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
    private const int LinearLutSize = 4096;
    private static readonly float[] SrgbToLinear = Enumerable.Range(0, 256).Select(i =>
    {
        float s = i / 255f;
        return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
    }).ToArray();
    private static readonly byte[] LinearToSrgb = Enumerable.Range(0, LinearLutSize + 1).Select(i =>
    {
        float linear = i / (float)LinearLutSize;
        float s = linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(s * 255f), 0, 255);
    }).ToArray();

    public static void Transform(
        byte[] source,
        byte[] destination,
        int width,
        int height,
        int stride,
        CorePixelFormat format,
        ColorAdjustment adjustment,
        float specularStrength = 0f)
    {
        int length = checked(stride * height);
        if (source.Length < length || destination.Length < length)
            throw new ArgumentException("Размер буфера меньше размера изображения.");
        if (ReferenceEquals(source, destination))
            throw new ArgumentException("Буфер назначения должен отличаться от исходного.", nameof(destination));

        Buffer.BlockCopy(source, 0, destination, 0, length);
        if (format != CorePixelFormat.Gray8 && specularStrength > 0.001f)
            ApplySpecularSuppression(destination, width, height, stride, format, specularStrength);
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

    public static BitmapSource TransformBitmapSource(BitmapSource source, ColorAdjustment adjustment,
        float specularStrength = 0f)
    {
        if (adjustment.IsNeutral && specularStrength <= 0.001f) return source;

        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        int stride = converted.PixelWidth * 4;
        var pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        var transformed = new byte[pixels.Length];
        Transform(pixels, transformed, converted.PixelWidth, converted.PixelHeight, stride,
            CorePixelFormat.Bgr32, adjustment, specularStrength);
        var result = BitmapSource.Create(converted.PixelWidth, converted.PixelHeight,
            converted.DpiX, converted.DpiY, PixelFormats.Bgr32, null, transformed, stride);
        result.Freeze();
        return result;
    }

    /// <summary>
    /// Approximate dichromatic specular reduction for gamma-encoded BGR8/BGR32 output.
    /// Values are linearized with the sRGB transfer curve, filtered, and encoded back.
    /// This is a display-space approximation, not a sensor-linear RAW operation.
    /// </summary>
    private static void ApplySpecularSuppression(byte[] pixels, int width, int height, int stride,
        CorePixelFormat format, float strength)
    {
        strength = float.IsFinite(strength) ? Math.Clamp(strength, 0f, 0.8f) : 0f;
        if (strength <= 0.001f || width <= 0 || height <= 0) return;
        int bytesPerPixel = format.BytesPerPixel();
        if (bytesPerPixel is not (3 or 4)) return;

        const float threshold = 0.40f;
        const float clipLevel = 0.96f;
        const float minValidLevel = 0.015f;
        int pixelCount = checked(width * height);
        float[] minMap = ArrayPool<float>.Shared.Rent(pixelCount);
        float[] guide = ArrayPool<float>.Shared.Rent(pixelCount);
        Parallel.For(0, height, y =>
        {
            int row = y * stride;
            int mapRow = y * width;
            for (int x = 0; x < width; x++)
            {
                int offset = row + x * bytesPerPixel;
                float b = SrgbToLinear[pixels[offset]];
                float g = SrgbToLinear[pixels[offset + 1]];
                float r = SrgbToLinear[pixels[offset + 2]];
                minMap[mapRow + x] = MathF.Min(r, MathF.Min(g, b));
                guide[mapRow + x] = MathF.Max(r, MathF.Max(g, b));
            }
        });

        // Estimate a local diffuse baseline on a quarter-resolution map. Radius 8 there
        // corresponds to about 32 source pixels; separable box passes are O(width*height).
        const int downsample = 4;
        const int localRadius = 8;
        int localWidth = Math.Max(1, (width + downsample - 1) / downsample);
        int localHeight = Math.Max(1, (height + downsample - 1) / downsample);
        var localBase = new float[checked(localWidth * localHeight)];
        Parallel.For(0, localHeight, ly =>
        {
            int y0 = ly * downsample;
            int y1 = Math.Min(height, y0 + downsample);
            for (int lx = 0; lx < localWidth; lx++)
            {
                int x0 = lx * downsample;
                int x1 = Math.Min(width, x0 + downsample);
                float sum = 0;
                int count = 0;
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    sum += minMap[y * width + x];
                    count++;
                }
                localBase[ly * localWidth + lx] = count > 0 ? sum / count : 0.08f;
            }
        });
        localBase = BoxBlur(localBase, localWidth, localHeight, localRadius);

        // Expand the local baseline, form a raw suppression map, and retain a per-pixel
        // ratio-preserving ceiling in minMap for the final safety clamp.
        float[] subtractMap = ArrayPool<float>.Shared.Rent(pixelCount);
        Parallel.For(0, height, y =>
        {
            float fy = Math.Clamp(y / (float)downsample, 0, localHeight - 1);
            int y0 = (int)fy;
            int y1 = Math.Min(y0 + 1, localHeight - 1);
            float wy = fy - y0;
            for (int x = 0; x < width; x++)
            {
                float fx = Math.Clamp(x / (float)downsample, 0, localWidth - 1);
                int x0 = (int)fx;
                int x1 = Math.Min(x0 + 1, localWidth - 1);
                float wx = fx - x0;
                float top = localBase[y0 * localWidth + x0] * (1 - wx) + localBase[y0 * localWidth + x1] * wx;
                float bottom = localBase[y1 * localWidth + x0] * (1 - wx) + localBase[y1 * localWidth + x1] * wx;
                float local = top * (1 - wy) + bottom * wy;
                int i = y * width + x;
                float min = minMap[i];
                float max = guide[i];
                float chroma = max - min;
                float t = Math.Clamp((max - threshold) / (1f - threshold), 0f, 1f);
                float highlightWeight = t * t * (3f - 2f * t);
                float chromaFactor = Math.Clamp(chroma * 4.5f + 0.30f, 0.30f, 1f);
                float subtract = MathF.Max(0f, min - local) * strength * highlightWeight * chromaFactor;
                if (max > 0.85f)
                    subtract += ((max - 0.85f) / 0.15f) * 0.10f * strength;
                subtractMap[i] = subtract;
                minMap[i] = MathF.Max(0f, min - local * 0.6f);
            }
        });

        // Edge-aware separable Gaussian approximation: smooth the correction map while
        // reducing propagation across strong changes in the input's maximum channel.
        float[] temporary = ArrayPool<float>.Shared.Rent(pixelCount);
        var rangeWeights = BuildRangeWeights(0.08f);
        SmoothSubtractMap(subtractMap, temporary, guide, width, height, horizontal: true, rangeWeights);
        SmoothSubtractMap(temporary, subtractMap, guide, width, height, horizontal: false, rangeWeights);

        Parallel.For(0, height, y =>
        {
            int mapRow = y * width;
            int byteRow = y * stride;
            for (int x = 0; x < width; x++)
            {
                int i = mapRow + x;
                int offset = byteRow + x * bytesPerPixel;
                float subtract = MathF.Min(subtractMap[i], minMap[i]);
                if (subtract <= 0) continue;
                float b = SrgbToLinear[pixels[offset]];
                float g = SrgbToLinear[pixels[offset + 1]];
                float r = SrgbToLinear[pixels[offset + 2]];
                pixels[offset] = EncodeLinear(Math.Clamp(b - subtract, 0f, 1f));
                pixels[offset + 1] = EncodeLinear(Math.Clamp(g - subtract, 0f, 1f));
                pixels[offset + 2] = EncodeLinear(Math.Clamp(r - subtract, 0f, 1f));
            }
        });
        ArrayPool<float>.Shared.Return(minMap);
        ArrayPool<float>.Shared.Return(guide);
        ArrayPool<float>.Shared.Return(subtractMap);
        ArrayPool<float>.Shared.Return(temporary);
    }

    private static float[] BoxBlur(float[] source, int width, int height, int radius)
    {
        var horizontal = new float[source.Length];
        var output = new float[source.Length];
        Parallel.For(0, height, y =>
        {
            int row = y * width;
            var prefix = new double[width + 1];
            for (int x = 0; x < width; x++) prefix[x + 1] = prefix[x] + source[row + x];
            for (int x = 0; x < width; x++)
            {
                int left = Math.Max(0, x - radius);
                int right = Math.Min(width - 1, x + radius);
                horizontal[row + x] = (float)((prefix[right + 1] - prefix[left]) / (right - left + 1));
            }
        });
        Parallel.For(0, width, x =>
        {
            var prefix = new double[height + 1];
            for (int y = 0; y < height; y++) prefix[y + 1] = prefix[y] + horizontal[y * width + x];
            for (int y = 0; y < height; y++)
            {
                int top = Math.Max(0, y - radius);
                int bottom = Math.Min(height - 1, y + radius);
                output[y * width + x] = (float)((prefix[bottom + 1] - prefix[top]) / (bottom - top + 1));
            }
        });
        return output;
    }

    private static float[] BuildRangeWeights(float sigma)
    {
        const int size = 1024;
        var weights = new float[size + 1];
        for (int i = 0; i <= size; i++)
        {
            float d = i / (float)size;
            weights[i] = MathF.Exp(-(d * d) / (2f * sigma * sigma));
        }
        return weights;
    }

    private static void SmoothSubtractMap(float[] source, float[] destination, float[] guide,
        int width, int height, bool horizontal, float[] rangeWeights)
    {
        const int radius = 3;
        float[] spatial = [0.1353f, 0.4111f, 0.8007f, 1f, 0.8007f, 0.4111f, 0.1353f];
        Parallel.For(0, horizontal ? height : width, outer =>
        {
            int length = horizontal ? width : height;
            for (int position = 0; position < length; position++)
            {
                int centerIndex = horizontal ? outer * width + position : position * width + outer;
                float centerGuide = guide[centerIndex];
                float weightedSum = 0;
                float weightSum = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int samplePosition = position + k;
                    if ((uint)samplePosition >= (uint)length) continue;
                    int sampleIndex = horizontal ? outer * width + samplePosition : samplePosition * width + outer;
                    float difference = MathF.Abs(guide[sampleIndex] - centerGuide);
                    int rangeIndex = Math.Clamp((int)MathF.Round(difference * 1024), 0, 1024);
                    float weight = spatial[k + radius] * rangeWeights[rangeIndex];
                    weightedSum += source[sampleIndex] * weight;
                    weightSum += weight;
                }
                destination[centerIndex] = weightSum > 0 ? weightedSum / weightSum : source[centerIndex];
            }
        });
    }

    private static byte EncodeLinear(float value)
    {
        int index = Math.Clamp((int)MathF.Round(value * LinearLutSize), 0, LinearLutSize);
        return LinearToSrgb[index];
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

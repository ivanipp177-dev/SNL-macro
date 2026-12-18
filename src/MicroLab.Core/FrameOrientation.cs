using System.Buffers;
using System.Runtime.InteropServices;

namespace MicroLab.Core;

/// <summary>
/// Компенсация крепления камеры. Три флага независимы.
/// Поворот на 180° вместе с обоими отражениями взаимно гасятся и не меняют кадр.
/// </summary>
public readonly record struct FrameOrientation(bool Rotate180, bool FlipHorizontal, bool FlipVertical)
{
    public bool IsIdentity => !Rotate180 && !FlipHorizontal && !FlipVertical;

    /// <summary>После сочетания кнопок левый и правый края меняются местами.</summary>
    public bool MirrorHorizontally => FlipHorizontal ^ Rotate180;

    /// <summary>После сочетания кнопок верх и низ меняются местами.</summary>
    public bool MirrorVertically => FlipVertical ^ Rotate180;

    public int ToBits() => (Rotate180 ? 1 : 0) | (FlipHorizontal ? 2 : 0) | (FlipVertical ? 4 : 0);

    public static FrameOrientation FromBits(int bits) =>
        new((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0);
}

/// <summary>
/// Поворот и отражение пикселей на месте. Размер кадра не меняется, поэтому калибровка мкм/пиксель остаётся прежней.
/// </summary>
public static class FrameOrientationTransform
{
    public static void Apply(FrameOrientation orientation, byte[] data, int width, int height, int stride, PixelFormat format)
    {
        if (!orientation.MirrorHorizontally && !orientation.MirrorVertically) return;
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int bpp = format.BytesPerPixel();
        int rowBytes = checked(width * bpp);
        if (stride < rowBytes) throw new ArgumentOutOfRangeException(nameof(stride));
        if (data.Length < (long)stride * height)
            throw new ArgumentException("Буфер меньше размера кадра.", nameof(data));

        if (orientation.MirrorVertically)
            ReverseRows(data, height, stride, rowBytes);
        if (orientation.MirrorHorizontally)
            ReversePixels(data, width, height, stride, bpp, rowBytes);
    }

    private static void ReverseRows(byte[] data, int height, int stride, int rowBytes)
    {
        byte[] temp = ArrayPool<byte>.Shared.Rent(rowBytes);
        try
        {
            for (int top = 0, bottom = height - 1; top < bottom; top++, bottom--)
            {
                int topOffset = top * stride;
                int bottomOffset = bottom * stride;
                Buffer.BlockCopy(data, topOffset, temp, 0, rowBytes);
                Buffer.BlockCopy(data, bottomOffset, data, topOffset, rowBytes);
                Buffer.BlockCopy(temp, 0, data, bottomOffset, rowBytes);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(temp);
        }
    }

    private static void ReversePixels(byte[] data, int width, int height, int stride, int bpp, int rowBytes)
    {
        if (width < 2) return;
        for (int y = 0; y < height; y++)
        {
            Span<byte> row = data.AsSpan(y * stride, rowBytes);
            if (bpp == 4)
                MemoryMarshal.Cast<byte, uint>(row).Reverse();
            else if (bpp == 1)
                row.Reverse();
            else
                ReverseTriplets(row, width);
        }
    }

    private static void ReverseTriplets(Span<byte> row, int width)
    {
        int left = 0;
        int right = width - 1;
        Span<byte> temp = stackalloc byte[3];
        while (left < right)
        {
            Span<byte> a = row.Slice(left * 3, 3);
            Span<byte> b = row.Slice(right * 3, 3);
            a.CopyTo(temp);
            b.CopyTo(a);
            temp.CopyTo(b);
            left++;
            right--;
        }
    }
}

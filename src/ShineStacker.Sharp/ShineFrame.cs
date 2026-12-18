namespace ShineStacker.Sharp;

/// <summary>An in-memory EDF frame. The library does not depend on an application's types.</summary>
public enum ShinePixelFormat
{
    Bgr24,
    Bgr32,
    Gray8,
}

public sealed class ShineFrame
{
    public ShineFrame(int width, int height, int stride, ShinePixelFormat format, byte[] pixels)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Frame dimensions must be positive.");
        int channels = format switch
        {
            ShinePixelFormat.Gray8 => 1,
            ShinePixelFormat.Bgr24 => 3,
            ShinePixelFormat.Bgr32 => 4,
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        if (stride < width * channels)
            throw new ArgumentOutOfRangeException(nameof(stride), "Stride is smaller than the frame width.");
        if (pixels is null || pixels.LongLength < (long)stride * height)
            throw new ArgumentException("The frame buffer is shorter than stride × height.", nameof(pixels));

        Width = width;
        Height = height;
        Stride = stride;
        Format = format;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public ShinePixelFormat Format { get; }
    public byte[] Pixels { get; }
}

using MicroLab.Core;

namespace MicroLab.Imaging;

/// <summary>Собственная копия кадра видеопотока, удерживаемая во временном EDF-стеке.</summary>
public sealed record EdfCaptureFrame(
    int Width,
    int Height,
    PixelFormat Format,
    int Stride,
    long Sequence,
    DateTimeOffset Timestamp,
    double ZoomMagnification,
    double FrontLensMagnification,
    byte[] Pixels);

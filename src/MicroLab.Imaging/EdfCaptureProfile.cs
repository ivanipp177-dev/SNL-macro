using MicroLab.Core;

namespace MicroLab.Imaging;

/// <summary>
/// Пределы диалога EDF. Высокое разрешение — наибольшее у камеры, остальные считаются низкими.
/// </summary>
public static class EdfCaptureProfile
{
    public const int MinFrames = 2;
    public const int LowFrameCap = 36;
    public const int HighFrameCap = 24;
    public const int DefaultLowFrames = LowFrameCap;
    public const int DefaultHighFrames = HighFrameCap;
    public const int DefaultLowIntervalMs = 200;
    public const int DefaultHighIntervalMs = 300;
    public const int IntervalStepMs = 50;
    public const int MinIntervalMs = 50;
    public const int MaxIntervalMs = 2000;

    public static bool IsHighResolution(int width, int height, IEnumerable<Resolution> available)
    {
        long area = checked((long)width * height);
        if (area <= 0) return false;
        long max = area;
        foreach (Resolution item in available)
        {
            if (item.Area > max) max = item.Area;
        }
        return area >= max;
    }

    public static int FrameCap(bool highResolution) => highResolution ? HighFrameCap : LowFrameCap;

    public static int ClampFrames(int value, bool highResolution)
    {
        int cap = FrameCap(highResolution);
        if (value < MinFrames) return MinFrames;
        return value > cap ? cap : value;
    }

    public static int SnapInterval(int value)
    {
        if (value < MinIntervalMs) return MinIntervalMs;
        if (value > MaxIntervalMs) return MaxIntervalMs;
        int steps = (int)Math.Round(value / (double)IntervalStepMs, MidpointRounding.AwayFromZero);
        int snapped = steps * IntervalStepMs;
        if (snapped < MinIntervalMs) return MinIntervalMs;
        return snapped > MaxIntervalMs ? MaxIntervalMs : snapped;
    }

    public static IReadOnlyList<int> FrameChoices(bool highResolution)
    {
        int cap = FrameCap(highResolution);
        var values = new int[cap - MinFrames + 1];
        for (int index = 0; index < values.Length; index++)
            values[index] = MinFrames + index;
        return values;
    }

    public static IReadOnlyList<int> IntervalChoices()
    {
        int count = (MaxIntervalMs - MinIntervalMs) / IntervalStepMs + 1;
        var values = new int[count];
        for (int index = 0; index < count; index++)
            values[index] = MinIntervalMs + index * IntervalStepMs;
        return values;
    }
}

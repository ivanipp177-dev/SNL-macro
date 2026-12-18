namespace MicroLab.Imaging;

/// <summary>
/// Решает, можно ли добавить следующий кадр EDF.
/// Число кадров задаёт профиль пользователя. Жёсткий предел 1 ГиБ не даёт одному стеку занять память без границы.
/// </summary>
public static class EdfCaptureLimits
{
    public const long HardLimitBytes = 1024L * 1024 * 1024;

    public readonly record struct Decision(bool Accept, string? StopReason);

    public static Decision Admit(long bufferedBytes, long nextFrameBytes, int heldFrames, int maxFrames)
    {
        int limit = maxFrames < 1 ? 1 : maxFrames;
        if (heldFrames >= limit)
            return new Decision(false, $"EDF-захват остановлен: набрано заданное число кадров ({heldFrames}).");

        if (nextFrameBytes <= 0 || nextFrameBytes > int.MaxValue || bufferedBytes < 0 || heldFrames < 0)
            return new Decision(false, "EDF-захват остановлен: кадр не помещается во временный буфер.");

        long next;
        try
        {
            next = checked(bufferedBytes + nextFrameBytes);
        }
        catch (OverflowException)
        {
            return new Decision(false, "EDF-захват остановлен: достигнут предел временного буфера.");
        }

        if (next > HardLimitBytes)
            return new Decision(false, "EDF-захват остановлен: достигнут предел временного буфера 1 ГиБ.");

        return new Decision(true, null);
    }
}

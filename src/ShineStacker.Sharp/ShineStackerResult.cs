namespace ShineStacker.Sharp;

public sealed record ShineStackerProgress(
    int Percent,
    string Phase,
    string Message,
    int Completed,
    int Total);

public sealed record ShineStageTiming(string Stage, double DurationMilliseconds);

/// <summary>Положение центра исходного кадра после rigid-выравнивания относительно опорного кадра.</summary>
public sealed record ShineFrameDisplacement(int FrameIndex, double X, double Y);

public sealed class ShineStackerResult
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int Stride { get; init; }
    public byte[] Pixels { get; init; } = [];
    public int FrameCount { get; init; }
    public int FramesUsed { get; init; }
    public int ReferenceFrameIndex { get; init; }
    public IReadOnlyList<ShineFrameDisplacement> Displacements { get; init; } = [];
    public string EngineName { get; init; } = "Shine Stacker Sharp";
    public IReadOnlyList<ShineStageTiming> StageTimings { get; init; } = [];
}

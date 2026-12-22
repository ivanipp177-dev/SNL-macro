using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MicroLab.Core;
using MicroLab.Imaging;

namespace MicroLab.App;

public sealed class EdfResolutionChoice
{
    public EdfResolutionChoice(Resolution resolution, bool isHigh)
    {
        Resolution = resolution;
        IsHigh = isHigh;
    }

    public Resolution Resolution { get; }
    public bool IsHigh { get; }
    public string Label => $"{Resolution.Width} × {Resolution.Height} — {(IsHigh ? "высокое" : "низкое")}";
    public override string ToString() => Label;
}

public sealed partial class EdfSettingsDraft : ObservableObject
{
    public EdfSettingsDraft(
        string userName,
        IEnumerable<Resolution> resolutions,
        Resolution? selectedResolution,
        int maxFramesLow,
        int maxFramesHigh,
        int intervalLowMs,
        int intervalHighMs,
        int countdownCount,
        int countdownIntervalMs,
        bool showDebugInfo,
        bool deleteStackFramesOnNewSession)
    {
        UserName = userName;
        var distinct = resolutions
            .Where(item => item.Width > 0 && item.Height > 0)
            .Distinct()
            .OrderBy(item => item.Area)
            .ThenBy(item => item.Width)
            .ToList();
        long maxArea = distinct.Count == 0 ? 0 : distinct.Max(item => item.Area);
        foreach (Resolution resolution in distinct)
            Resolutions.Add(new EdfResolutionChoice(resolution, maxArea > 0 && resolution.Area >= maxArea));
        _selectedResolution = Find(selectedResolution) ?? Resolutions.FirstOrDefault();
        _maxFramesLow = EdfCaptureProfile.ClampFrames(maxFramesLow, highResolution: false);
        _maxFramesHigh = EdfCaptureProfile.ClampFrames(maxFramesHigh, highResolution: true);
        _intervalLowMs = EdfCaptureProfile.SnapInterval(intervalLowMs);
        _intervalHighMs = EdfCaptureProfile.SnapInterval(intervalHighMs);
        _countdownCount = Math.Clamp(countdownCount, 3, 10);
        _countdownStepSeconds = Math.Clamp(Math.Round(countdownIntervalMs / 100.0, MidpointRounding.AwayFromZero) / 10.0, 0.2, 1.0);
        _showDebugInfo = showDebugInfo;
        _deleteStackFramesOnNewSession = deleteStackFramesOnNewSession;
    }

    public string UserName { get; }
    public ObservableCollection<EdfResolutionChoice> Resolutions { get; } = [];
    public IReadOnlyList<int> LowFrameOptions { get; } = EdfCaptureProfile.FrameChoices(false);
    public IReadOnlyList<int> HighFrameOptions { get; } = EdfCaptureProfile.FrameChoices(true);
    public IReadOnlyList<int> IntervalOptions { get; } = EdfCaptureProfile.IntervalChoices();
    public IReadOnlyList<int> CountdownCountOptions { get; } = Enumerable.Range(3, 8).ToArray();
    public IReadOnlyList<double> CountdownStepOptions { get; } =
        Enumerable.Range(2, 9).Select(value => value / 10.0).ToArray();
    public bool HasResolutions => Resolutions.Count > 0;

    [ObservableProperty] private EdfResolutionChoice? _selectedResolution;
    [ObservableProperty] private int _maxFramesLow;
    [ObservableProperty] private int _maxFramesHigh;
    [ObservableProperty] private int _intervalLowMs;
    [ObservableProperty] private int _intervalHighMs;
    [ObservableProperty] private int _countdownCount;
    [ObservableProperty] private double _countdownStepSeconds;
    [ObservableProperty] private bool _showDebugInfo;
    [ObservableProperty] private bool _deleteStackFramesOnNewSession;

    public string ActiveLimitText => SelectedResolution is { } choice
        ? choice.IsHigh
            ? $"Для выбранного разрешения действует высокий предел: не больше {MaxFramesHigh} кадров, задержка {IntervalHighMs} мс."
            : $"Для выбранного разрешения действует низкий предел: не больше {MaxFramesLow} кадров, задержка {IntervalLowMs} мс."
        : "Камера ещё не сообщила разрешения. Пределы сохранятся и будут применены, когда камера откроется.";

    partial void OnSelectedResolutionChanged(EdfResolutionChoice? value) => OnPropertyChanged(nameof(ActiveLimitText));
    partial void OnMaxFramesLowChanged(int value) => OnPropertyChanged(nameof(ActiveLimitText));
    partial void OnMaxFramesHighChanged(int value) => OnPropertyChanged(nameof(ActiveLimitText));
    partial void OnIntervalLowMsChanged(int value) => OnPropertyChanged(nameof(ActiveLimitText));
    partial void OnIntervalHighMsChanged(int value) => OnPropertyChanged(nameof(ActiveLimitText));

    public void Normalize()
    {
        MaxFramesLow = EdfCaptureProfile.ClampFrames(MaxFramesLow, highResolution: false);
        MaxFramesHigh = EdfCaptureProfile.ClampFrames(MaxFramesHigh, highResolution: true);
        IntervalLowMs = EdfCaptureProfile.SnapInterval(IntervalLowMs);
        IntervalHighMs = EdfCaptureProfile.SnapInterval(IntervalHighMs);
        CountdownCount = Math.Clamp(CountdownCount, 3, 10);
        double steps = Math.Round(CountdownStepSeconds * 10, MidpointRounding.AwayFromZero) / 10.0;
        CountdownStepSeconds = Math.Clamp(steps, 0.2, 1.0);
    }

    private EdfResolutionChoice? Find(Resolution? resolution)
    {
        if (resolution is not { Width: > 0, Height: > 0 } wanted) return null;
        return Resolutions.FirstOrDefault(item =>
            item.Resolution.Width == wanted.Width && item.Resolution.Height == wanted.Height);
    }
}

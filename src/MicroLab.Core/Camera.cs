namespace MicroLab.Core;

/// <summary>Режим разрешения камеры. <see cref="Index"/> — номер режима у самой камеры.</summary>
public readonly record struct Resolution(int Index, int Width, int Height)
{
    public long Area => (long)Width * Height;
    public override string ToString() => $"{Width} x {Height}";
}

/// <summary>Описание найденной камеры.</summary>
public sealed record CameraInfo(
    string Provider,
    string Id,
    string Name,
    bool IsMono,
    IReadOnlyList<Resolution> Resolutions)
{
    /// <summary>Hardware model name, if the provider can report it separately from the display label.</summary>
    public string? Model { get; init; }
    public override string ToString() => Name;
}

public enum CameraFaultKind
{
    Error,
    Disconnected,
    NoFrameTimeout,
}

public sealed record CameraFault(CameraFaultKind Kind, string Message);

/// <summary>Источник камер одного типа (ToupTek, эмулятор, в будущем — другие производители).</summary>
public interface ICameraProvider
{
    string Name { get; }
    IReadOnlyList<CameraInfo> Enumerate();
    ICamera Open(CameraInfo info);
}

/// <summary>
/// Открытая камера. События <see cref="FrameArrived"/>, <see cref="Faulted"/> и
/// <see cref="ExposureChanged"/> приходят из потока камеры, НЕ из UI-потока.
/// </summary>
public interface ICamera : IDisposable
{
    CameraInfo Info { get; }
    Resolution? CurrentResolution { get; }
    bool IsRunning { get; }

    /// <summary>Запустить (или перезапустить) поток кадров в указанном разрешении.</summary>
    void Start(Resolution resolution);
    void Stop();

    /// <summary>Получить lease последнего кадра. Его необходимо освободить после чтения.</summary>
    FrameLease? AcquireLatestFrame();

    /// <summary>Сигнал о появлении нового кадра; payload не удерживает буфер.</summary>
    event EventHandler? FrameArrived;
    event EventHandler<CameraFault>? Faulted;
    event EventHandler? ExposureChanged;

    /// <summary>Фактическая частота кадров за последние секунды.</summary>
    double MeasuredFps { get; }
    long TotalFrames { get; }

    /// <summary>Управление изображением; null, если камера его не поддерживает.</summary>
    ICameraImageControls? Controls { get; }
}

/// <summary>
/// Компенсация положения камеры. Преобразование выполняется до публикации кадра,
/// поэтому предпросмотр, снимок, видео и EDF видят одно и то же изображение.
/// </summary>
public interface ICameraOrientation
{
    FrameOrientation Orientation { get; set; }
}

/// <summary>Экспозиция, усиление, баланс белого.</summary>
public interface ICameraImageControls
{
    bool AutoExposure { get; set; }
    uint ExposureTimeUs { get; set; }
    (uint Min, uint Max) ExposureTimeRange { get; }

    /// <summary>Аналоговое усиление в процентах (100 = 1x).</summary>
    ushort Gain { get; set; }
    /// <summary>null — усиление не поддерживается.</summary>
    (ushort Min, ushort Max)? GainRange { get; }

    bool SupportsWhiteBalance { get; }
    void WhiteBalanceOnce();
}

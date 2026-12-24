using MicroLab.Core;
using MicroLab.Recording;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MicroLab.Capture;

/// <summary>Настройки захвата.</summary>
public sealed class CaptureSettings
{
    public int MinWidth { get; set; } = ResolutionPolicy.DefaultMinWidth;
    public int MinHeight { get; set; } = ResolutionPolicy.DefaultMinHeight;
    public Resolution? VideoResolution { get; set; }
    public Resolution? PhotoResolution { get; set; }
    public string SnapshotPrefix { get; set; } = "snap";
    /// <summary>Папка снимков; пустая строка означает использовать OutputDirectory.</summary>
    public string SnapshotDirectory { get; set; } = string.Empty;
    public string OutputDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "video");
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    /// <summary>Частота записи; 0 — по фактической частоте камеры.</summary>
    public double RecordFps { get; set; }
}

/// <summary>
/// Сеанс захвата: открытие камеры, выбор разрешения по правилу «не меньше Min», запись и снимки.
/// Не зависит от WPF — используется основной программой, тестовыми приложениями и тестами.
/// Методы вызываются из одного (UI) потока; события камеры пробрасываются как есть (из потока камеры).
/// </summary>
public sealed class CaptureSession : IDisposable
{
    private readonly IReadOnlyList<ICameraProvider> _providers;
    private readonly ILogger<CaptureSession>? _logger;
    private readonly object _stateLock = new();
    private VideoRecorder? _recorder;
    private CameraInfo? _lastCameraInfo;
    private FrameOrientation _orientation;
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectTask;
    private int _reconnectAttempt;
    private bool _disposed;

    public CaptureSession(IEnumerable<ICameraProvider> providers, CaptureSettings settings,
        ILogger<CaptureSession>? logger = null)
    {
        _providers = providers.ToList();
        Settings = settings;
        _logger = logger;
    }

    public CaptureSettings Settings { get; }
    public ICamera? Camera { get; private set; }
    /// <summary>Поворот и отражения, применяемые к кадрам открытой камеры и к следующей открытой.</summary>
    public FrameOrientation Orientation => _orientation;
    /// <summary>Разрешения, доступные пользователю (после фильтра), по возрастанию.</summary>
    public IReadOnlyList<Resolution> Resolutions { get; private set; } = [];
    /// <summary>false — камера не поддерживает минимальное разрешение, показаны все.</summary>
    public bool MinResolutionSupported { get; private set; } = true;
    public bool IsRecording => _recorder is not null;
    public VideoRecorder? Recorder => _recorder;

    /// <summary>Камера сообщила о сбое (из потока камеры). Запись к этому моменту уже остановлена.</summary>
    public event EventHandler<CameraFault>? CameraFaulted;
    /// <summary>Камера успешно открылась после сбоя.</summary>
    public event EventHandler<CameraReconnectedEventArgs>? CameraReconnected;
    /// <summary>Состояние автоматического переподключения изменилось (true — выполняется).</summary>
    public event Action<bool>? ReconnectingChanged;
    public event EventHandler<CameraReconnectFailureEventArgs>? ReconnectAttemptFailed;
    public bool IsReconnecting { get; private set; }

    public IReadOnlyList<CameraInfo> FindCameras()
    {
        var list = new List<CameraInfo>();
        foreach (var p in _providers) list.AddRange(p.Enumerate());
        return list;
    }

    /// <summary>Открыть камеру и запустить её в наименьшем подходящем разрешении.</summary>
    public ICamera Open(CameraInfo info)
    {
        lock (_stateLock)
        {
            CancelReconnectCore();
            CloseCore();
            _disposed = false;
            return OpenCore(info);
        }
    }

    private ICamera OpenCore(CameraInfo info)
    {
        var provider = _providers.FirstOrDefault(p => p.Name == info.Provider)
            ?? throw new InvalidOperationException($"Нет модуля камер «{info.Provider}».");
        Resolutions = ResolutionPolicy.AtLeast(info.Resolutions, Settings.MinWidth, Settings.MinHeight, out bool found);
        MinResolutionSupported = found;
        if (Resolutions.Count == 0) throw new InvalidOperationException("Камера не сообщила ни одного разрешения.");
        var cam = provider.Open(info);
        if (cam is ICameraOrientation oriented)
            oriented.Orientation = _orientation;
        cam.Faulted += OnFaulted;
        try
        {
            var allResolutions = info.Resolutions.Distinct().OrderBy(r => r.Area).ThenBy(r => r.Width).ToArray();
            var preferred = Settings.VideoResolution is { } saved
                ? allResolutions.FirstOrDefault(r => r.Index == saved.Index && r.Width == saved.Width && r.Height == saved.Height)
                : default;
            var initial = Settings.VideoResolution is not null && allResolutions.Contains(preferred)
                ? preferred
                : Resolutions[0];
            cam.Start(initial);
        }
        catch
        {
            cam.Faulted -= OnFaulted;
            cam.Dispose();
            throw;
        }
        Camera = cam;
        _lastCameraInfo = info;
        return cam;
    }

    /// <summary>Задать компенсацию ориентации. Следующий кадр уже приходит повёрнутым или отражённым.</summary>
    public void SetOrientation(FrameOrientation orientation)
    {
        _orientation = orientation;
        if (Camera is ICameraOrientation camera)
            camera.Orientation = orientation;
    }

    public void ChangeResolution(Resolution r)
    {
        var cam = Camera ?? throw new InvalidOperationException("Камера не открыта.");
        if (IsRecording) throw new InvalidOperationException("Остановите запись перед сменой разрешения.");
        cam.Start(r);
    }

    public void Close()
    {
        lock (_stateLock)
        {
            CancelReconnectCore();
            CloseCore();
        }
    }

    private void CloseCore()
    {
        TryStopRecording();
        if (Camera is { } c)
        {
            c.Faulted -= OnFaulted;
            Camera = null;
            try { c.Dispose(); }
            catch (Exception ex) { _logger?.LogWarning(ex, "Error disposing camera {CameraName}", c.Info.Name); }
        }
        Camera = null;
        Resolutions = [];
    }

    private void OnFaulted(object? sender, CameraFault fault)
    {
        CameraInfo? info;
        lock (_stateLock)
        {
            // Ignore late callbacks from a camera that has already been closed/replaced.
            if (_disposed || !ReferenceEquals(Camera, sender)) return;
            info = _lastCameraInfo;
        }

        // Any fault can leave the device handle or stream in a bad state. Stop recording
        // before trying to create a fresh camera session.
        TryStopRecording();
        _logger?.LogError("Camera fault ({FaultKind}): {Message}", fault.Kind, fault.Message);
        CameraFaulted?.Invoke(this, fault);
        if (info is not null) BeginReconnect(info, sender);
    }

    private void BeginReconnect(CameraInfo info, object? faultedCamera)
    {
        lock (_stateLock)
        {
            if (_disposed || !ReferenceEquals(Camera, faultedCamera) || _reconnectCts is not null) return;
            var reconnectCts = new CancellationTokenSource();
            _reconnectCts = reconnectCts;
            _reconnectAttempt = 0;
            SetReconnecting(true);
            _reconnectTask = Task.Run(() => ReconnectLoopAsync(info, reconnectCts.Token));
        }
    }

    private async Task ReconnectLoopAsync(CameraInfo info, CancellationToken cancellationToken)
    {
        TimeSpan[] delays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int attempt = Interlocked.Increment(ref _reconnectAttempt);
                var delay = delays[Math.Min(attempt - 1, delays.Length - 1)];
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                ICamera? restored = null;
                Exception? failure = null;
                lock (_stateLock)
                {
                    if (_disposed || cancellationToken.IsCancellationRequested) return;
                    try
                    {
                        CloseCore();
                        restored = OpenCore(info);
                        Settings.VideoResolution = restored.CurrentResolution;
                        _logger?.LogInformation("Camera {CameraName} reconnected on attempt {Attempt}", info.Name, attempt);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        CloseCore();
                        _logger?.LogWarning(ex, "Camera {CameraName} reconnect attempt {Attempt} failed", info.Name, attempt);
                    }
                }

                if (restored is not null)
                {
                    SetReconnecting(false);
                    CameraReconnected?.Invoke(this, new CameraReconnectedEventArgs(restored));
                    return;
                }
                if (failure is not null)
                    ReconnectAttemptFailed?.Invoke(this, new CameraReconnectFailureEventArgs(info, attempt, failure));
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_stateLock)
            {
                if (_reconnectCts?.Token == cancellationToken)
                {
                    _reconnectCts.Dispose();
                    _reconnectCts = null;
                    _reconnectTask = null;
                    SetReconnecting(false);
                }
            }
        }
    }

    private void CancelReconnectCore()
    {
        if (_reconnectCts is { } cts)
        {
            _reconnectCts = null;
            cts.Cancel();
            cts.Dispose();
        }
        _reconnectTask = null;
        SetReconnecting(false);
    }

    private void SetReconnecting(bool value)
    {
        if (IsReconnecting == value) return;
        IsReconnecting = value;
        ReconnectingChanged?.Invoke(value);
    }

    private void TryStopRecording()
    {
        var r = Interlocked.Exchange(ref _recorder, null);
        if (r is null) return;
        try { r.Stop(); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Could not finalize video recording during camera shutdown"); }
        finally
        {
            try { r.Dispose(); }
            catch (Exception ex) { _logger?.LogWarning(ex, "Could not dispose video recorder during camera shutdown"); }
        }
    }

    /// <summary>Частота, с которой будет идти запись при текущих настройках.</summary>
    public double EffectiveRecordFps()
    {
        if (Settings.RecordFps > 0) return Settings.RecordFps;
        double fps = Camera?.MeasuredFps ?? 0;
        return fps > 0.5 ? Math.Max(1, Math.Round(fps)) : 25;
    }

    public VideoRecorder StartRecording()
    {
        var cam = Camera ?? throw new InvalidOperationException("Камера не открыта.");
        if (IsRecording) return _recorder!;
        using var initialLease = cam.AcquireLatestFrame()
            ?? throw new InvalidOperationException("Камера ещё не прислала ни одного кадра.");
        var frame = initialLease.Frame;
        string path = Path.Combine(Settings.OutputDirectory, $"video_{DateTime.Now:yyyyMMdd_HHmmss}{Settings.Codec.Extension()}");
        var options = new VideoRecordingOptions(path, frame.Width, frame.Height, frame.Format, EffectiveRecordFps(), Settings.Codec);
        _recorder = VideoRecorder.Start(options, cam.AcquireLatestFrame);
        _logger?.LogInformation("Video recording started: {Path} ({Width}x{Height} at {Fps} fps)",
            options.Path, options.Width, options.Height, options.Fps);
        return _recorder;
    }

    public RecordingResult StopRecording()
    {
        var r = Interlocked.Exchange(ref _recorder, null) ?? throw new InvalidOperationException("Запись не идёт.");
        try
        {
            var result = r.Stop();
            _logger?.LogInformation("Video recording saved to {Path}: {Frames} frames, {Duration}",
                result.Path, result.Frames, result.Duration);
            return result;
        }
        finally { r.Dispose(); }
    }

    /// <summary>Сохранить текущий кадр в PNG. Возвращает путь к файлу.</summary>
    public string Snapshot()
    {
        using var lease = CapturePhotoFrame();
        var frame = lease.Frame;
        string prefix = SanitizeFileName(Settings.SnapshotPrefix);
        if (string.IsNullOrWhiteSpace(prefix)) prefix = "snap";
        string directory = string.IsNullOrWhiteSpace(Settings.SnapshotDirectory)
            ? Settings.OutputDirectory
            : Settings.SnapshotDirectory;
        string path = Path.Combine(directory, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
        PngWriter.Save(frame, path);
        _logger?.LogInformation("Snapshot saved to {Path}", path);
        return path;
    }

    /// <summary>Получить кадр в разрешении для фото и затем вернуть камеру в режим видео.</summary>
    public FrameLease CapturePhotoFrame()
    {
        var cam = Camera ?? throw new InvalidOperationException("Камера не открыта.");
        var previousResolution = cam.CurrentResolution;
        Resolution? photoResolution = null;
        if (Settings.PhotoResolution is { } preferred)
            photoResolution = cam.Info.Resolutions.FirstOrDefault(r => r.Index == preferred.Index &&
                r.Width == preferred.Width && r.Height == preferred.Height);
        if (photoResolution is { Width: 0 }) photoResolution = null;
        var targetResolution = photoResolution ?? previousResolution;
        bool changedResolution = targetResolution is { } target && target != previousResolution;
        if (changedResolution && IsRecording)
            throw new InvalidOperationException("Остановите запись, чтобы камера могла переключиться на разрешение для фото.");

        FrameLease? lease = null;
        try
        {
            if (changedResolution && targetResolution is { } photo)
                cam.Start(photo);

            // Camera.Start is asynchronous: wait for the first available frame instead of
            // failing immediately (or returning a stale frame from the previous mode).
            lease = WaitForPhotoFrame(cam, targetResolution, TimeSpan.FromSeconds(3));
            if (lease is null)
                throw new InvalidOperationException(changedResolution
                    ? "Не удалось получить первый кадр в выбранном разрешении для фото."
                    : "Не удалось получить первый кадр с камеры для снимка.");
        }
        catch
        {
            lease?.Dispose();
            if (changedResolution && previousResolution is { } restoreAfterFailure)
            {
                try { cam.Start(restoreAfterFailure); } catch { /* preserve the original failure */ }
            }
            throw;
        }

        if (changedResolution && previousResolution is { } restore)
        {
            try { cam.Start(restore); }
            catch
            {
                lease?.Dispose();
                throw;
            }
        }
        return lease ?? throw new InvalidOperationException("Нет кадра для снимка.");
    }

    private static FrameLease? WaitForPhotoFrame(ICamera camera, Resolution? expectedResolution, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var frame = camera.AcquireLatestFrame();
            if (frame is null)
            {
                Thread.Sleep(20);
                continue;
            }
            if (expectedResolution is not { } expected ||
                frame.Frame.Width == expected.Width && frame.Frame.Height == expected.Height)
                return frame;
            frame.Dispose();
            Thread.Sleep(20);
        }
        return null;
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string((value ?? string.Empty).Where(c => !invalid.Contains(c)).ToArray()).Trim();
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            _disposed = true;
            CancelReconnectCore();
            CloseCore();
        }
    }
}

public sealed class CameraReconnectedEventArgs(ICamera camera) : EventArgs
{
    public ICamera Camera { get; } = camera;
}

/// <summary>Результат неудачной попытки автоматического переподключения.</summary>
public sealed class CameraReconnectFailureEventArgs(CameraInfo camera, int attempt, Exception error) : EventArgs
{
    public CameraInfo Camera { get; } = camera;
    public int Attempt { get; } = attempt;
    public Exception Error { get; } = error;
}

/// <summary>Модуль сеанса захвата.</summary>
public sealed class CaptureModule : IMicroLabModule
{
    public string Name => "Сеанс захвата";
    public void Register(IServiceCollection services)
    {
        services.AddSingleton<CaptureSettings>();
        services.AddSingleton<CaptureSession>();
    }
}

using System.IO;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicroLab.Capture;
using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Recording;
using MicroLab.Wpf;
using Microsoft.Extensions.Logging;

using MicroLab.Measurement;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;
using EdfFrameData = MicroLab.Imaging.EdfCaptureFrame;
using EdfReportData = MicroLab.Imaging.EdfPreprocessingReport;
using EdfStackImage = MicroLab.Imaging.EdfStackedImage;

namespace MicroLab.App;

public sealed partial class MainViewModel
{
    private const long EdfBufferLimitBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan EdfCaptureInterval = TimeSpan.FromMilliseconds(200);
    private readonly object _edfCaptureGate = new();
    private readonly List<EdfFrameData> _edfCapturedFrames = [];
    private ICamera? _edfCaptureCamera;
    private Resolution? _edfCaptureResolution;
    private long _edfBufferedBytes;
    private long _edfLastSequence = -1;
    private DateTimeOffset _edfLastCapturedAt = DateTimeOffset.MinValue;
    private int _edfZoomMagnification;
    private double _edfFrontLensMagnification = 1.0;
    private CalibrationScale? _edfCaptureCalibrationScale;
    private CalibrationKey? _edfCaptureCalibrationKey;
    private string _edfCaptureCameraId = string.Empty;
    private string _edfCaptureCameraName = string.Empty;
    private bool _edfCaptureActive;
    private Task? _edfSaveTask;

    [ObservableProperty] private bool _isEdfCapturing;
    [ObservableProperty] private int _edfCapturedFrameCount;
    [ObservableProperty] private bool _isEdfPreprocessing;
    [ObservableProperty] private bool _isEdfSaving;
    [ObservableProperty] private int _selectedEdfAlgorithm = 1;
    public string? LastEdfStackPath { get; private set; }
    public EdfReportData? LastEdfPreprocessingReport { get; private set; }
    public EdfStackImage? LastEdfStackedImage { get; private set; }

    public string EdfCaptureButtonText => IsEdfSaving
        ? "Сохраняю…"
        : IsEdfCapturing ? $"Стоп EDF ({EdfCapturedFrameCount})"
        : EdfCapturedFrameCount > 0 ? $"EDF ({EdfCapturedFrameCount})" : "EDF";
    public string EdfCaptureButtonToolTip => IsEdfSaving
        ? "Идёт автоматическое сохранение исходного EDF-стека в папку сеансов."
        : IsEdfCapturing
        ? "Остановить захват кадров; после остановки массив будет автоматически сохранён."
        : EdfCapturedFrameCount > 0
            ? "Начать новый захват фокусного стека; приложение запросит подтверждение перед заменой текущего буфера."
            : "Начать захват кадров видеорежима для будущей EDF-обработки.";
    public string EdfPreprocessButtonText => IsEdfPreprocessing
        ? "Стекинг…"
        : EdfCapturedFrameCount > 0 ? $"Стекинг ({EdfCapturedFrameCount})" : "Стекинг EDF";
    public IReadOnlyList<EdfFrameData> EdfCapturedFrames
    {
        get { lock (_edfCaptureGate) return _edfCapturedFrames.ToArray(); }
    }

    private bool CanOpen() => SelectedCamera is not null && !IsRecording && !IsEdfCapturing && !IsEdfSaving;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open()
    {
        if (SelectedCamera is not { } selected) return;

        Presenter.Attach(null);
        try
        {
            var cam = _session.Open(selected);
            _logger?.LogInformation("Opened camera {CameraName} ({CameraId})", cam.Info.Name, cam.Info.Id);
            RecordSessionEvent("camera", $"Открыта камера {cam.Info.Name}.");
            if (cam.Controls is { } controls)
                controls.AutoExposure = _preferences.AutoExposureOnStartup;
            Presenter.Attach(cam);
            _syncing = true;
            Resolutions.Clear();
            foreach (var r in cam.Info.Resolutions.Distinct().OrderBy(r => r.Area).ThenBy(r => r.Width))
                Resolutions.Add(r);
            SelectedResolution = cam.CurrentResolution;
            _session.Settings.VideoResolution = cam.CurrentResolution;
            _syncing = false;
            Warning = _session.MinResolutionSupported
                ? (Ffmpeg.IsAvailable ? null : Warning)
                : $"Камера не поддерживает {_session.Settings.MinWidth}x{_session.Settings.MinHeight}; показаны все разрешения.";
            cam.ExposureChanged += OnExposureChanged;
            LoadControls();
            Status = $"Открыта: {cam.Info.Name}";
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to open camera {CameraName}", selected.Name);
            _syncing = false;
            Presenter.Attach(null);
            _session.Close();
            Resolutions.Clear();
            SelectedResolution = null;
            Status = $"Не удалось открыть камеру «{selected.Name}»";
            Warning = "Ошибка подключения к камере: " + ex.Message;
        }
        NotifyState();
    }

    private bool CanClose() => IsOpen;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        StopEdfCapture("EDF-захват остановлен при закрытии камеры.");
        Presenter.Attach(null);
        RecordSessionEvent("camera", "Камера закрыта оператором.");
        _session.Close();
        Resolutions.Clear();
        Status = "Камера закрыта";
        FrameInfo = "";
        RecordInfo = "";
        NotifyState();
    }

    partial void OnSelectedResolutionChanged(Resolution? value)
    {
        if (_syncing || value is null || !IsOpen || value == _session.Camera!.CurrentResolution) return;
        if (IsEdfCapturing)
            StopEdfCapture("EDF-захват остановлен: изменилось разрешение видео.");
        _session.ChangeResolution(value.Value);
        _session.Settings.VideoResolution = value;
        _preferences.VideoResolution = value;
        _preferences.Save();
        NotifyCalibrationState();
    }

    private void OnExposureChanged(object? sender, EventArgs e) =>
        App.Current.Dispatcher.BeginInvoke(LoadControls);

    private void LoadControls()
    {
        var c = _session.Camera?.Controls;
        if (c is null) return;
        _syncing = true;
        try
        {
            var (min, max) = c.ExposureTimeRange;
            ExposureMinMs = min / 1000.0;
            ExposureMaxMs = Math.Min(max / 1000.0, 2000);
            ExposureMs = c.ExposureTimeUs / 1000.0;
            ExposureSliderValue = ExposureToSlider(ExposureMs, ExposureMinMs, ExposureMaxMs);
            AutoExposure = c.AutoExposure;
            GainSupported = c.GainRange is not null;
            if (c.GainRange is { } g) { GainMin = g.Min; GainMax = g.Max; Gain = c.Gain; }
            WhiteBalanceSupported = c.SupportsWhiteBalance;
            WhiteBalanceChecked = false;
        }
        finally { _syncing = false; }
    }

    partial void OnAutoExposureChanged(bool value)
    {
        if (_syncing || _session.Camera?.Controls is not { } c) return;
        c.AutoExposure = value;
    }

    partial void OnToneChanged(double value)
    {
        OnPropertyChanged(nameof(ToneLabel));
        ApplyColorAdjustment();
    }

    partial void OnSaturationChanged(double value)
    {
        OnPropertyChanged(nameof(SaturationLabel));
        ApplyColorAdjustment();
    }

    partial void OnBrightnessChanged(double value)
    {
        OnPropertyChanged(nameof(BrightnessLabel));
        ApplyColorAdjustment();
    }

    partial void OnContrastChanged(double value)
    {
        OnPropertyChanged(nameof(ContrastLabel));
        ApplyColorAdjustment();
    }

    partial void OnGammaChanged(double value)
    {
        OnPropertyChanged(nameof(GammaLabel));
        ApplyColorAdjustment();
    }

    private ColorAdjustment CurrentColorAdjustment => new(Tone, Saturation, Brightness, Contrast, Gamma);

    private void ApplyColorAdjustment()
    {
        var adjustment = CurrentColorAdjustment;
        Presenter.SetColorAdjustment(adjustment);
        RefreshSelectedSnapshotColorAdjustment(adjustment);
    }

    private void RefreshSelectedSnapshotColorAdjustment(ColorAdjustment? adjustment = null)
    {
        if (SelectedWorkspaceTab is not SnapshotTab snapshot) return;
        snapshot.DisplayImage = ColorAdjustmentProcessor.TransformBitmapSource(
            snapshot.Image, adjustment ?? CurrentColorAdjustment);
    }

    partial void OnExposureSliderValueChanged(double value)
    {
        if (_syncing) return;
        double exposure = SliderToExposure(value, ExposureMinMs, ExposureMaxMs);
        exposure = Math.Clamp(RoundToOneSignificantDigit(exposure), ExposureMinMs, ExposureMaxMs);
        ExposureMs = exposure;

        double snappedPosition = ExposureToSlider(exposure, ExposureMinMs, ExposureMaxMs);
        if (Math.Abs(ExposureSliderValue - snappedPosition) > 0.01)
        {
            _syncing = true;
            ExposureSliderValue = snappedPosition;
            _syncing = false;
        }
    }

    partial void OnExposureMsChanged(double value)
    {
        OnPropertyChanged(nameof(ExposureDisplayText));
        if (_syncing || AutoExposure || _session.Camera?.Controls is not { } c) return;
        c.ExposureTimeUs = (uint)Math.Max(1, value * 1000);
    }

    private static double SliderToExposure(double sliderValue, double minMs, double maxMs)
    {
        minMs = Math.Max(minMs, 0.001);
        if (maxMs <= minMs) return minMs;
        double position = Math.Clamp(sliderValue / 100.0, 0, 1);
        double pivot = Math.Clamp(30, minMs, maxMs);
        if (pivot <= minMs || pivot >= maxMs)
            return Math.Exp(Math.Log(minMs) + position * (Math.Log(maxMs) - Math.Log(minMs)));

        double logMin = Math.Log(minMs);
        double logPivot = Math.Log(pivot);
        double logMax = Math.Log(maxMs);
        return position <= 0.5
            ? Math.Exp(logMin + position * 2 * (logPivot - logMin))
            : Math.Exp(logPivot + (position - 0.5) * 2 * (logMax - logPivot));
    }

    private static double ExposureToSlider(double exposureMs, double minMs, double maxMs)
    {
        minMs = Math.Max(minMs, 0.001);
        if (maxMs <= minMs) return 0;
        double exposure = Math.Clamp(exposureMs, minMs, maxMs);
        double pivot = Math.Clamp(30, minMs, maxMs);
        if (pivot <= minMs || pivot >= maxMs)
            return 100 * (Math.Log(exposure) - Math.Log(minMs)) / (Math.Log(maxMs) - Math.Log(minMs));

        if (exposure <= pivot)
            return 50 * (Math.Log(exposure) - Math.Log(minMs)) / (Math.Log(pivot) - Math.Log(minMs));
        return 50 + 50 * (Math.Log(exposure) - Math.Log(pivot)) / (Math.Log(maxMs) - Math.Log(pivot));
    }

    private static double RoundToOneSignificantDigit(double value)
    {
        if (!double.IsFinite(value) || value <= 0) return 0;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        return Math.Round(value / magnitude, MidpointRounding.AwayFromZero) * magnitude;
    }

    private static string FormatExposure(double milliseconds)
    {
        double rounded = RoundToOneSignificantDigit(milliseconds);
        if (rounded <= 0) return "0";
        int exponent = (int)Math.Floor(Math.Log10(rounded));
        int decimals = Math.Max(0, -exponent);
        string format = decimals == 0 ? "0" : "0." + new string('0', decimals);
        return rounded.ToString(format, System.Globalization.CultureInfo.CurrentCulture);
    }

    partial void OnWhiteBalanceCheckedChanged(bool value)
    {
        if (!_syncing && value && _session.Camera?.Controls is { SupportsWhiteBalance: true } controls)
            controls.WhiteBalanceOnce();
    }

    partial void OnGainChanged(double value)
    {
        if (_syncing || _session.Camera?.Controls is not { } c || !GainSupported) return;
        c.Gain = (ushort)Math.Round(value);
    }

    private bool CanRecord() => IsOpen && (IsRecording || (!IsEdfCapturing && !IsEdfPreprocessing && !IsEdfSaving && Ffmpeg.IsAvailable));

    [RelayCommand(CanExecute = nameof(CanRecord))]
    private void ToggleRecord()
    {
        if (IsRecording)
        {
            var r = _session.StopRecording();
            RecordInfo = $"Сохранено: {Path.GetFileName(r.Path)} ({r.Duration:mm\\:ss}, кадров {r.Frames}, повторов {r.RepeatedFrames})";
            Status = "Запись сохранена: " + r.Path;
        }
        else
        {
            ApplySettings();
            var rec = _session.StartRecording();
            Status = $"Запись: {rec.Options.Path}  ({rec.Options.Width}x{rec.Options.Height}, {rec.Options.Fps:0.##} к/с)";
        }
        NotifyState();
    }

    private bool CanSnapshot() => IsOpen && !IsEdfCapturing;

    [RelayCommand(CanExecute = nameof(CanSnapshot))]
    private void Snapshot() => SaveCurrentFrame();

    private bool CanToggleEdfCapture() => IsOpen &&
        (IsEdfCapturing || (!IsRecording && !IsEdfPreprocessing && !IsEdfSaving));

    [RelayCommand(CanExecute = nameof(CanToggleEdfCapture))]
    private void ToggleEdfCapture()
    {
        if (IsEdfCapturing)
        {
            StopEdfCapture();
            return;
        }

        ICamera? camera = _session.Camera;
        if (camera is null || camera.CurrentResolution is not { } resolution) return;
        if (EdfCapturedFrameCount > 0 && MessageBox.Show(Application.Current.MainWindow,
            "Начать новый стек? Текущий временный буфер будет заменён. Отмена сохранит собранные кадры.",
            "Заменить EDF-буфер", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        CalibrationLookup captureCalibration = FindCalibrationLookup(
            resolution.Width, resolution.Height, CurrentObjectiveMagnification, null, camera.Info.Id);
        lock (_edfCaptureGate)
        {
            _edfCapturedFrames.Clear();
            _edfBufferedBytes = 0;
            _edfLastSequence = -1;
            _edfLastCapturedAt = DateTimeOffset.MinValue;
            _edfCaptureCamera = camera;
            _edfCaptureCameraId = camera.Info.Id;
            _edfCaptureCameraName = camera.Info.Name;
            _edfCaptureResolution = resolution;
            _edfZoomMagnification = CurrentObjectiveMagnification;
            _edfFrontLensMagnification = CurrentFrontLensMagnification;
            _edfCaptureCalibrationScale = captureCalibration.Scale;
            _edfCaptureCalibrationKey = captureCalibration.Key;
            _edfCaptureActive = true;
        }

        camera.FrameArrived += OnEdfFrameArrived;
        IsEdfCapturing = true;
        EdfCapturedFrameCount = 0;
        LastEdfStackPath = null;
        LastEdfPreprocessingReport = null;
        LastEdfStackedImage = null;
        OnPropertyChanged(nameof(LastEdfStackPath));
        OnPropertyChanged(nameof(LastEdfPreprocessingReport));
        OnPropertyChanged(nameof(LastEdfStackedImage));
        OnPropertyChanged(nameof(EdfCapturedFrames));
        Status = $"EDF-захват начат: {resolution.Width}×{resolution.Height}, кадры копируются во временный буфер.";
        RefreshEdfCaptureState();
    }

    [RelayCommand]
    private void SelectEdfAlgorithm1() => SetEdfAlgorithm(1);

    [RelayCommand]
    private void SelectEdfAlgorithm2() => SetEdfAlgorithm(2);

    [RelayCommand]
    private void SelectEdfAlgorithm3() => SetEdfAlgorithm(3);

    [RelayCommand]
    private void SelectEdfAlgorithm4() => SetEdfAlgorithm(4);

    private void SetEdfAlgorithm(int algorithm)
    {
        SelectedEdfAlgorithm = algorithm;
        OnPropertyChanged(nameof(IsEdfAlgorithm1Selected));
        OnPropertyChanged(nameof(IsEdfAlgorithm2Selected));
        OnPropertyChanged(nameof(IsEdfAlgorithm3Selected));
        OnPropertyChanged(nameof(IsEdfAlgorithm4Selected));
        OnPropertyChanged(nameof(EdfAlgorithmDescription));
    }

    public bool IsEdfAlgorithm1Selected => SelectedEdfAlgorithm == 1;
    public bool IsEdfAlgorithm2Selected => SelectedEdfAlgorithm == 2;
    public bool IsEdfAlgorithm3Selected => SelectedEdfAlgorithm == 3;
    public bool IsEdfAlgorithm4Selected => SelectedEdfAlgorithm == 4;

    public string EdfAlgorithmDescription => SelectedEdfAlgorithm switch
    {
        1 => "Прямое совмещение каждого кадра с эталоном на уменьшенном изображении.",
        2 => "При слабом совпадении с эталоном использует накопленные сдвиги соседних кадров.",
        3 => "Соседние кадры, монотонное сглаживание траектории и уточнение сдвига до пикселя.",
        _ => "Shine Stacker: rigid-выравнивание кадров и PyramidTilesStack с halo reduction. Требуется Python с пакетом shinestacker.",
    };

    private bool CanPreprocessEdf() => !IsEdfCapturing && !IsEdfSaving && !IsEdfPreprocessing && EdfCapturedFrameCount > 0;

    [RelayCommand(CanExecute = nameof(CanPreprocessEdf))]
    private async Task PreprocessEdf()
    {
        IReadOnlyList<EdfFrameData> frames = EdfCapturedFrames;
        if (frames.Count == 0) return;

        IsEdfPreprocessing = true;
        OnPropertyChanged(nameof(EdfPreprocessButtonText));
        RefreshEdfCaptureState();
        Status = $"Предварительная обработка EDF-стека: {frames.Count} кадров…";
        var algorithm = (MicroLab.Imaging.EdfAlignmentAlgorithm)Math.Clamp(SelectedEdfAlgorithm, 1, 3);
        var overallTimer = Stopwatch.StartNew();
        try
        {
            EdfReportData? report = null;
            EdfStackImage image;
            if (SelectedEdfAlgorithm == 4)
            {
                string worker = Path.Combine(AppContext.BaseDirectory, "Tools", "shinestacker_worker.py");
                using var cancellation = new CancellationTokenSource();
                var progressWindow = new EdfProgressWindow(cancellation.Cancel);
                if (Application.Current.MainWindow is { } progressOwner)
                    progressWindow.Owner = progressOwner;
                progressWindow.Show();
                var progress = new Progress<ShineStackerProgress>(progressWindow.UpdateProgress);
                var runnerTimer = Stopwatch.StartNew();
                try
                {
                    image = await ShineStackerRunner.StackAsync(
                        LastEdfStackPath, frames, _edfCaptureCameraId, _edfCaptureCameraName,
                        _preferences.ShineStackerPythonExecutable, worker, progress, cancellation.Token);
                }
                finally
                {
                    if (progressWindow.IsVisible) progressWindow.Close();
                }
                runnerTimer.Stop();
                image = image with
                {
                    StageTimings = image.StageTimings.Append(new EdfProcessingStageTiming(
                        "Полный вызов Shine Stacker (запуск, обмен файлами и результат)",
                        runnerTimer.Elapsed.TotalMilliseconds)).ToArray(),
                };
                Status = $"{image.MethodName}: использовано {image.FramesUsed} из {image.FrameCount} кадров; " +
                    $"результат {image.Width}×{image.Height}. Исходный стек не изменён.";
            }
            else
            {
                (report, image) = await Task.Run(() =>
                {
                    var analysisTimer = Stopwatch.StartNew();
                    EdfReportData measured = MicroLab.Imaging.EdfStackPreprocessor.Analyze(frames, algorithm);
                    analysisTimer.Stop();
                    var fusionTimer = Stopwatch.StartNew();
                    EdfStackImage stacked = MicroLab.Imaging.EdfFocusStacker.Stack(frames, measured);
                    fusionTimer.Stop();
                    stacked = stacked with
                    {
                        StageTimings =
                        [
                            new EdfProcessingStageTiming("Предварительный анализ и выравнивание", analysisTimer.Elapsed.TotalMilliseconds),
                            new EdfProcessingStageTiming("EDF-фьюжн и формирование пикселей результата", fusionTimer.Elapsed.TotalMilliseconds),
                        ],
                    };
                    return (measured, stacked);
                });
                Status = report.Summary +
                    $" Пробный стек: использовано {image.FramesUsed} из {image.FrameCount} кадров с компенсацией трансляционного сдвига.";
            }

            overallTimer.Stop();
            image = image with
            {
                StageTimings = image.StageTimings.Append(new EdfProcessingStageTiming(
                    "Общее время обработки в MicroLab", overallTimer.Elapsed.TotalMilliseconds)).ToArray(),
            };
            LastEdfPreprocessingReport = report;
            LastEdfStackedImage = image;
            OnPropertyChanged(nameof(LastEdfPreprocessingReport));
            OnPropertyChanged(nameof(LastEdfStackedImage));

            AddEdfResultTab(image, frames);
            if (report is not null)
            {
                var reportWindow = new EdfPreprocessingWindow(report);
                if (Application.Current.MainWindow is { } owner) reportWindow.Owner = owner;
                reportWindow.ShowDialog();
            }
        }
        catch (OperationCanceledException)
        {
            Status = "Обработка EDF отменена оператором.";
        }
        catch (Exception ex)
        {
            Warning = "Не удалось выполнить предварительную обработку EDF: " + ex.Message;
            Status = "Предварительная обработка EDF не завершена.";
        }
        finally
        {
            IsEdfPreprocessing = false;
            OnPropertyChanged(nameof(EdfPreprocessButtonText));
            RefreshEdfCaptureState();
        }
    }

    private SnapshotTab AddEdfResultTab(EdfStackImage result, IReadOnlyList<EdfFrameData> sourceFrames)
    {
        EdfFrameData source = sourceFrames[0];
        System.Windows.Media.PixelFormat displayFormat = result.Format switch
        {
            MicroLab.Core.PixelFormat.Gray8 => System.Windows.Media.PixelFormats.Gray8,
            MicroLab.Core.PixelFormat.Bgr24 => System.Windows.Media.PixelFormats.Bgr24,
            _ => System.Windows.Media.PixelFormats.Bgr32,
        };
        BitmapSource bitmap = BitmapSource.Create(result.Width, result.Height, 96, 96,
            displayFormat, null, result.Pixels, result.Stride);
        bitmap.Freeze();

        CalibrationKey? outputCalibrationKey = _edfCaptureCalibrationKey is { } sourceKey
            ? sourceKey with { Width = result.Width, Height = result.Height }
            : null;
        var metadata = new ImageDocumentMetadata
        {
            ImageWidth = result.Width,
            ImageHeight = result.Height,
            ObjectiveMagnification = _edfZoomMagnification > 0 ? _edfZoomMagnification : source.ZoomMagnification,
            MicrometersPerPixelX = _edfCaptureCalibrationScale?.MicrometersPerPixelX,
            MicrometersPerPixelY = _edfCaptureCalibrationScale?.MicrometersPerPixelY,
            CalibrationScaleIsAuthoritative = true,
            CalibrationKey = outputCalibrationKey,
            Camera = new CameraSettingsSnapshot(null, _edfCaptureCameraId, _edfCaptureCameraName,
                source.Width, source.Height, source.Format, source.Timestamp, null, null, null),
        };

        string fileName = $"EDF_Result_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
        string directory = string.IsNullOrWhiteSpace(_preferences.SessionDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            : _preferences.SessionDirectory;
        string path = Path.GetFullPath(Path.Combine(directory, fileName));
        string scaleLabel = _edfCaptureCalibrationScale is { } scale
            ? $"Калибровка сохранена от исходного изображения: {scale.MicrometersPerPixelX.ToString("G6", CultureInfo.CurrentCulture)} × " +
              $"{scale.MicrometersPerPixelY.ToString("G6", CultureInfo.CurrentCulture)} мкм/пиксель; " +
              "масштаб физического пикселя не пересчитан по размерам выходного снимка."
            : "Калибровка исходного разрешения не задана; автоматический пересчёт по выходному размеру отключён.";
        var tab = new SnapshotTab(path, bitmap, metadata)
        {
            ProcessingSummary = $"EDF: {result.MethodName}; кадров {result.FramesUsed}/{result.FrameCount}; " +
                $"исходные кадры {source.Width}×{source.Height}, итог {result.Width}×{result.Height}. {scaleLabel} " +
                "Замеры относятся к одному прогону; длительности вложенных стадий/действий пересекаются и не суммируются.",
            ProcessingStageTimings = result.StageTimings,
        };
        WorkspaceTabs.Add(tab);
        SelectedWorkspaceTab = tab;
        OnPropertyChanged(nameof(SelectedImageInfo));
        return tab;
    }

    private void StopEdfCapture(string? reason = null)
    {
        ICamera? camera;
        int count;
        long bytes;
        EdfFrameData[] frames;
        lock (_edfCaptureGate)
        {
            if (!_edfCaptureActive && !IsEdfCapturing) return;
            _edfCaptureActive = false;
            camera = _edfCaptureCamera;
            _edfCaptureCamera = null;
            count = _edfCapturedFrames.Count;
            bytes = _edfBufferedBytes;
            frames = _edfCapturedFrames.ToArray();
        }

        if (camera is not null) camera.FrameArrived -= OnEdfFrameArrived;
        IsEdfCapturing = false;
        EdfCapturedFrameCount = count;
        OnPropertyChanged(nameof(EdfCapturedFrames));
        string stopSummary = reason ?? $"EDF-захват остановлен: {count} кадров, {bytes / (1024.0 * 1024.0):0.0} МиБ.";
        if (frames.Length > 0)
        {
            IsEdfSaving = true;
            Status = stopSummary + " Автоматически сохраняю исходный стек…";
            RefreshEdfCaptureState();
            string parentDirectory = Path.Combine(_preferences.SessionDirectory, "EDF_Stacks");
            _edfSaveTask = PersistEdfCaptureAsync(frames, parentDirectory, _edfCaptureCameraId,
                _edfCaptureCameraName, stopSummary);
        }
        else
        {
            Status = stopSummary + " Сохранять нечего: кадры не успели попасть в буфер.";
            RefreshEdfCaptureState();
        }
    }

    private async Task PersistEdfCaptureAsync(EdfFrameData[] frames, string parentDirectory,
        string cameraId, string cameraName, string stopSummary)
    {
        string? savedPath = null;
        Exception? saveError = null;
        try
        {
            savedPath = await Task.Run(() => MicroLab.Imaging.EdfCaptureStore.Save(
                parentDirectory, cameraId, cameraName, frames)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            saveError = ex;
        }

        void CompleteOnUiThread()
        {
            IsEdfSaving = false;
            if (savedPath is not null)
            {
                LastEdfStackPath = savedPath;
                OnPropertyChanged(nameof(LastEdfStackPath));
                Status = $"{stopSummary} Исходный EDF-стек сохранён: {savedPath}";
            }
            else
            {
                Warning = "Не удалось автоматически сохранить EDF-стек. Кадры остались в памяти: " + saveError?.Message;
                Status = stopSummary + " Сохранение не удалось; исходный буфер оставлен в памяти.";
            }
            RefreshEdfCaptureState();
        }

        try
        {
            if (Application.Current?.Dispatcher is { HasShutdownStarted: false } dispatcher)
                dispatcher.BeginInvoke(CompleteOnUiThread);
        }
        catch
        {
            // The stack has already been saved; the application may be closing.
        }
    }

    private void OnEdfFrameArrived(object? sender, EventArgs e)
    {
        if (sender is not ICamera camera) return;
        using FrameLease? lease = camera.AcquireLatestFrame();
        if (lease is null) return;
        Frame frame = lease.Frame;
        bool stopForResolution = false;
        bool stopForMemory = false;
        int capturedCount = 0;

        lock (_edfCaptureGate)
        {
            if (!_edfCaptureActive || !ReferenceEquals(camera, _edfCaptureCamera)) return;
            if (_edfCaptureResolution is not { } expected ||
                frame.Width != expected.Width || frame.Height != expected.Height)
            {
                stopForResolution = true;
                _edfCaptureActive = false;
            }
            else if (frame.Sequence == _edfLastSequence ||
                     frame.Timestamp - _edfLastCapturedAt < EdfCaptureInterval)
            {
                return;
            }
            else
            {
                long byteCount = checked((long)frame.Stride * frame.Height);
                if (byteCount > int.MaxValue || _edfBufferedBytes + byteCount > EdfBufferLimitBytes)
                {
                    stopForMemory = true;
                    _edfCaptureActive = false;
                }
                else
                {
                    // Keep a private, tightly sized copy: the camera's pooled frame buffer
                    // is reused as soon as this callback's lease is released.
                    var pixels = new byte[(int)byteCount];
                    Buffer.BlockCopy(frame.Data, 0, pixels, 0, (int)byteCount);
                    _edfCapturedFrames.Add(new EdfFrameData(frame.Width, frame.Height, frame.Format,
                        frame.Stride, frame.Sequence, frame.Timestamp, _edfZoomMagnification,
                        _edfFrontLensMagnification, pixels));
                    _edfBufferedBytes += byteCount;
                    _edfLastSequence = frame.Sequence;
                    _edfLastCapturedAt = frame.Timestamp;
                    capturedCount = _edfCapturedFrames.Count;
                }
            }
        }

        if (stopForResolution || stopForMemory)
        {
            App.Current.Dispatcher.BeginInvoke(() => StopEdfCapture(stopForResolution
                ? "EDF-захват остановлен: разрешение кадра изменилось. Буфер сохранён."
                : "EDF-захват остановлен: достигнут лимит временного буфера 512 МиБ."));
            return;
        }
        if (capturedCount > 0)
        {
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                if (!IsEdfCapturing) return;
                EdfCapturedFrameCount = capturedCount;
                PreprocessEdfCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(EdfPreprocessButtonText));
                OnPropertyChanged(nameof(EdfCapturedFrames));
                OnPropertyChanged(nameof(EdfCaptureButtonText));
                OnPropertyChanged(nameof(EdfCaptureButtonToolTip));
            });
        }
    }

    private void RefreshEdfCaptureState()
    {
        OnPropertyChanged(nameof(EdfCaptureButtonText));
        OnPropertyChanged(nameof(EdfCaptureButtonToolTip));
        OnPropertyChanged(nameof(EdfPreprocessButtonText));
        OnPropertyChanged(nameof(CanChangeResolution));
        OnPropertyChanged(nameof(CanChangeCamera));
        ToggleEdfCaptureCommand.NotifyCanExecuteChanged();
        PreprocessEdfCommand.NotifyCanExecuteChanged();
        ToggleRecordCommand.NotifyCanExecuteChanged();
        SnapshotCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
    }

    private void ApplySettings()
    {
        var s = _session.Settings;
        s.Codec = SelectedCodec.Codec;
        s.OutputDirectory = OutputDirectory;
        if (!string.Equals(_preferences.VideoDirectory, OutputDirectory, StringComparison.OrdinalIgnoreCase))
        {
            _preferences.VideoDirectory = OutputDirectory;
            _preferences.Save();
        }
        s.RecordFps = double.TryParse(FpsText.Replace(',', '.'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0 ? f : 0;
    }

    private void Tick()
    {
        var cam = _session.Camera;
        if (cam is null) return;
        var r = cam.CurrentResolution;
        FrameInfo = $"{r?.Width}x{r?.Height}   {cam.MeasuredFps:0.0} к/с   кадров: {cam.TotalFrames}";
        NotifyCalibrationState();
        if (_session.Recorder is { } rec)
        {
            RecordInfo = rec.Error is { } err
                ? "Ошибка записи: " + err
                : $"REC {rec.Duration:hh\\:mm\\:ss}   кадров {rec.Frames}, повторов {rec.RepeatedFrames}";
        }
    }

    private void OnCameraFaulted(object? sender, CameraFault fault)
    {
        _logger?.LogError("Camera fault {FaultKind}: {FaultMessage}", fault.Kind, fault.Message);
        App.Current.Dispatcher.BeginInvoke(() =>
        {
            StopEdfCapture("EDF-захват остановлен из-за сбоя камеры.");
            Presenter.Attach(null);
            RecordSessionEvent("camera", "Сбой камеры: " + fault.Message);
            Status = "Сбой камеры; выполняется переподключение…";
            Warning = "Сбой камеры: " + fault.Message + ". Идёт автоматическое восстановление.";
            NotifyState();
        });
    }

    private void OnReconnectingChanged(bool isReconnecting)
    {
        App.Current.Dispatcher.BeginInvoke(() =>
        {
            if (isReconnecting)
                Status = "Переподключение камеры…";
        });
    }

    private void OnReconnectAttemptFailed(object? sender, CameraReconnectFailureEventArgs e)
    {
        _logger?.LogWarning(e.Error, "Reconnect attempt {Attempt} failed for {CameraName}", e.Attempt, e.Camera.Name);
        App.Current.Dispatcher.BeginInvoke(() =>
        {
            RecordSessionEvent("camera", $"Попытка переподключения {e.Attempt} не удалась: {e.Error.Message}");
            Status = $"Переподключение камеры: попытка {e.Attempt} не удалась";
            Warning = "Камера пока недоступна; приложение продолжит попытки автоматически. " + e.Error.Message;
        });
    }

    private void OnCameraReconnected(object? sender, CameraReconnectedEventArgs e)
    {
        _logger?.LogInformation("Camera {CameraName} reconnected", e.Camera.Info.Name);
        App.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_session.Camera != e.Camera) return;
            Presenter.Attach(e.Camera);
            RecordSessionEvent("camera", $"Камера {e.Camera.Info.Name} повторно подключена.");
            e.Camera.ExposureChanged += OnExposureChanged;
            if (e.Camera.Controls is { } controls)
                controls.AutoExposure = _preferences.AutoExposureOnStartup;
            _syncing = true;
            Resolutions.Clear();
            foreach (var resolution in e.Camera.Info.Resolutions.Distinct().OrderBy(r => r.Area).ThenBy(r => r.Width))
                Resolutions.Add(resolution);
            SelectedCamera = e.Camera.Info;
            SelectedResolution = e.Camera.CurrentResolution;
            _syncing = false;
            LoadControls();
            FrameInfo = string.Empty;
            RecordInfo = string.Empty;
            Warning = !Ffmpeg.IsAvailable
                ? "ffmpeg не найден: запись видео недоступна. Установите: winget install Gyan.FFmpeg"
                : (!_session.MinResolutionSupported
                    ? $"Камера не поддерживает {_session.Settings.MinWidth}x{_session.Settings.MinHeight}; показаны все разрешения."
                    : null);
            Status = $"Камера восстановлена: {e.Camera.Info.Name}";
            NotifyState();
            NotifyCalibrationState();
        });
    }

}

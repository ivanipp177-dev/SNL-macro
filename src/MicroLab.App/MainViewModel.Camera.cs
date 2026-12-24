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
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicroLab.Capture;
using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Recording;
using MicroLab.Wpf;
using ShineStacker.Sharp;
using ShineProgress = ShineStacker.Sharp.ShineStackerProgress;
using Microsoft.Extensions.Logging;

using MicroLab.Measurement;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;
using EdfFrameData = MicroLab.Imaging.EdfCaptureFrame;
using EdfReportData = MicroLab.Imaging.EdfPreprocessingReport;
using EdfStackImage = MicroLab.Imaging.EdfStackedImage;

namespace MicroLab.App;

public sealed partial class MainViewModel
{
    private readonly object _edfCaptureGate = new();
    private CancellationTokenSource? _edfCountdownCancellation;
    private TimeSpan _edfCaptureInterval = TimeSpan.FromMilliseconds(EdfCaptureProfile.DefaultLowIntervalMs);
    private int _edfCaptureMaxFrames = EdfCaptureProfile.DefaultLowFrames;
    private readonly List<EdfFrameData> _edfCapturedFrames = [];
    private ICamera? _edfCaptureCamera;
    private Resolution? _edfCaptureResolution;
    private long _edfBufferedBytes;
    private long _edfLastSequence = -1;
    private DateTimeOffset _edfLastCapturedAt = DateTimeOffset.MinValue;
    private bool _edfGlareFusionActive;
    private bool _edfSkipNextExposureFrame;
    private EdfCapturedFrame? _edfPendingBaseFrame;
    private ICameraImageControls? _edfExposureControls;
    private bool _edfPreviousAutoExposure;
    private uint _edfPreviousExposureUs;
    private uint _edfBaseExposureUs;
    private uint _edfShortExposureUs;
    private ushort _edfFixedGain;
    private double _edfZoomMagnification;
    private double _edfFrontLensMagnification = 1.0;
    private CalibrationScale? _edfCaptureCalibrationScale;
    private CalibrationKey? _edfCaptureCalibrationKey;
    private string _edfCaptureCameraId = string.Empty;
    private string _edfCaptureCameraName = string.Empty;
    private bool _edfCaptureActive;
    private Task? _edfSaveTask;
    private sealed record HdrCapturedFrame(int Width, int Height, MicroLab.Core.PixelFormat Format,
        int Stride, int GainPercent, uint ExposureTimeUs, byte[] Pixels, DateTimeOffset Timestamp);
    private sealed record EdfCapturedFrame(int Width, int Height, MicroLab.Core.PixelFormat Format,
        int Stride, long Sequence, DateTimeOffset Timestamp, byte[] Pixels);

    [ObservableProperty] private bool _isEdfCapturing;
    [ObservableProperty] private bool _isEdfCountdownActive;
    [ObservableProperty] private int _edfCountdownValue;
    [ObservableProperty] private int _edfCapturedFrameCount;
    [ObservableProperty] private bool _isEdfPreprocessing;
    [ObservableProperty] private bool _isEdfSaving;
    [ObservableProperty] private bool _isHdrCapturing;
    [ObservableProperty] private double _hdrTestK = HdrHighlightFusion.DefaultK;
    [ObservableProperty] private double _hdrTestX = HdrHighlightFusion.DefaultX;
    [ObservableProperty] private bool _glareSuppressionEnabled;
    [ObservableProperty] private bool _excludeCoincidentEdfFrames;
    [ObservableProperty] private bool _isEdfDisplacementCurveVisible;

    partial void OnExcludeCoincidentEdfFramesChanged(bool value)
    {
        _preferences.ExcludeCoincidentEdfFrames = value;
        _preferences.Save();
    }
    public string? LastEdfStackPath { get; private set; }
    public EdfReportData? LastEdfPreprocessingReport { get; private set; }
    public EdfStackImage? LastEdfStackedImage { get; private set; }

    public string EdfCaptureButtonText => IsEdfSaving
        ? "Сохраняю…"
        : IsEdfCountdownActive ? $"Отмена EDF ({EdfCountdownValue})"
        : IsEdfCapturing ? $"Стоп EDF ({EdfCapturedFrameCount})"
        : EdfCapturedFrameCount > 0 ? $"EDF ({EdfCapturedFrameCount})" : "EDF";
    public string EdfCaptureButtonToolTip => IsEdfSaving
        ? "Идёт автоматическое сохранение исходного EDF-стека в папку сеансов."
        : IsEdfCountdownActive
        ? "Отменить обратный отсчёт и не начинать EDF-захват."
        : IsEdfCapturing
        ? "Остановить захват кадров; после остановки массив будет автоматически сохранён."
        : EdfCapturedFrameCount > 0
            ? "Начать новый захват фокусного стека; приложение запросит подтверждение перед заменой текущего буфера."
            : "Начать захват кадров видеорежима для будущей EDF-обработки.";
    public string EdfPreprocessButtonText => IsEdfPreprocessing
        ? "Стекинг…"
        : EdfCapturedFrameCount > 0 ? $"Стекинг ({EdfCapturedFrameCount})" : "Стекинг EDF";
    public bool IsEdfHudVisible => IsEdfCountdownActive || IsEdfCapturing || EdfCapturedFrameCount > 0;
    public string EdfHudText => IsEdfCountdownActive
        ? $"EDF через {EdfCountdownValue}"
        : $"{EdfCapturedFrameCount}/{_edfCaptureMaxFrames}";
    public double EdfHudFontSize => IsEdfCountdownActive ? 48 : 32;
    public double EdfCaptureProgress => _edfCaptureMaxFrames <= 0
        ? 0
        : Math.Clamp(EdfCapturedFrameCount * 100.0 / _edfCaptureMaxFrames, 0, 100);
    public string HdrCaptureButtonText => IsHdrCapturing ? "HDR…" : "HDR-тест";
    public string HdrTestKLabel => HdrTestK.ToString("0.00", CultureInfo.CurrentCulture);
    public string HdrTestXLabel => HdrTestX.ToString("0.00", CultureInfo.CurrentCulture);

    partial void OnHdrTestKChanged(double value) => OnPropertyChanged(nameof(HdrTestKLabel));
    partial void OnHdrTestXChanged(double value) => OnPropertyChanged(nameof(HdrTestXLabel));
    partial void OnGlareSuppressionEnabledChanged(bool value) => SnapshotCommand.NotifyCanExecuteChanged();
    public IReadOnlyList<EdfFrameData> EdfCapturedFrames
    {
        get { lock (_edfCaptureGate) return _edfCapturedFrames.ToArray(); }
    }

    public string RegisterConnectedCamera()
    {
        if (!_identity.IsAdmin) throw new UnauthorizedAccessException("Регистрация камеры доступна только Admin.");
        if (_session.Camera is null && SelectedCamera is not null) OpenCommand.Execute(null);
        var camera = _session.Camera;
        if (camera is not ICameraIdentity identity)
            throw new InvalidOperationException("Сначала подключите камеру ToupTek и откройте видеопоток.");

        string serial = identity.SerialNumber;
        if (string.IsNullOrWhiteSpace(serial))
            throw new InvalidOperationException("Камера не вернула серийный номер.");
        var entry = new RegisteredCamera(camera.Info.Provider, identity.Model.Trim(), serial.Trim(), DateTimeOffset.Now);
        _preferences.RegisteredCameras.RemoveAll(c =>
            string.Equals(c.Provider, entry.Provider, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(c.SerialNumber, entry.SerialNumber, StringComparison.OrdinalIgnoreCase));
        _preferences.RegisteredCameras.Add(entry);
        _preferences.Save();

        // The user confirmed all legacy camera-path IDs belong to this single physical ToupTek camera.
        List<CalibrationRecordModel> migrated = _calibrationRecords
            .Select(record => new CalibrationRecordModel(
                new CalibrationKey(entry.SerialNumber, record.Key.ObjectiveMagnification,
                    record.Key.Width, record.Key.Height, record.Key.FrontLensMagnification,
                    record.Key.CMountMagnification),
                record.MicrometersPerPixelX, record.MicrometersPerPixelY, record.CalibratedAt, record.Source))
            .GroupBy(record => record.Key)
            .Select(group => group.OrderByDescending(record => record.CalibratedAt).First())
            .ToList();
        CalibrationStore.Save(migrated);
        _calibrationRecords = migrated.ToArray();
        _calibrationService.ReplaceRecords(_calibrationRecords);
        NotifyCalibrationState();
        return $"Камера зарегистрирована.\nМодель: {entry.Model}\nS/N: {entry.SerialNumber}\nСтарые калибровки привязаны к S/N.";
    }

    private static string CalibrationCameraIdentity(ICamera camera) =>
        camera is ICameraIdentity identity && !string.IsNullOrWhiteSpace(identity.SerialNumber)
            ? identity.SerialNumber
            : camera.Info.Id;

    private bool CanOpen() => SelectedCamera is not null && !IsRecording && !IsEdfCapturing && !IsEdfCountdownActive && !IsHdrCapturing && !IsEdfSaving;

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
            Presenter.Attach(cam);
            _syncing = true;
            Resolutions.Clear();
            foreach (var r in cam.Info.Resolutions.Distinct().OrderBy(r => r.Area).ThenBy(r => r.Width))
                Resolutions.Add(r);
            SelectedResolution = cam.CurrentResolution;
            SelectedPhotoResolution = ResolvePhotoResolution(cam.Info, _preferences.PhotoResolution) ?? cam.CurrentResolution;
            _session.Settings.PhotoResolution = SelectedPhotoResolution;
            _session.Settings.VideoResolution = cam.CurrentResolution;
            _syncing = false;
            Warning = _session.MinResolutionSupported
                ? (Ffmpeg.IsAvailable ? null : Warning)
                : $"Камера не поддерживает {_session.Settings.MinWidth}x{_session.Settings.MinHeight}; показаны все разрешения.";
            cam.ExposureChanged += OnExposureChanged;
            WhiteBalanceRunStatus = "На этой камере ещё не запускался";
            LoadControls();
            ApplySavedEdfResolutionDefault();
            ApplyStartupCameraControls();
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

    private bool CanClose() => IsOpen && !IsEdfCountdownActive && !IsHdrCapturing;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close()
    {
        if (IsEdfCountdownActive) _edfCountdownCancellation?.Cancel();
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

    partial void OnSelectedPhotoResolutionChanged(Resolution? value)
    {
        if (_syncing || value is null) return;
        _session.Settings.PhotoResolution = value;
        _preferences.PhotoResolution = value;
        _preferences.Save();
    }

    private static Resolution? ResolvePhotoResolution(CameraInfo info, Resolution? preferred)
    {
        if (preferred is not { } selected) return null;
        var match = info.Resolutions.FirstOrDefault(r => r.Index == selected.Index &&
            r.Width == selected.Width && r.Height == selected.Height);
        return match.Width > 0 && match.Height > 0 ? match : null;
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
        // Оперативная смена на панели «Камера — Разрешение» не меняет сохранённое разрешение EDF по умолчанию.
        NotifyCalibrationState();
    }

    private static string CameraOrientationMark(FrameOrientation orientation)
    {
        if (orientation.IsIdentity) return string.Empty;
        var parts = new List<string>(3);
        if (orientation.Rotate180) parts.Add("180°");
        if (orientation.FlipHorizontal) parts.Add("гор.");
        if (orientation.FlipVertical) parts.Add("верт.");
        return string.Join(" ", parts);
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
        exposure = Math.Clamp(CameraExposureScale.RoundToOneSignificantDigit(exposure), ExposureMinMs, ExposureMaxMs);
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

    private static double SliderToExposure(double sliderValue, double minMs, double maxMs) =>
        CameraExposureScale.ToExposure(sliderValue, minMs, maxMs);

    private static double ExposureToSlider(double exposureMs, double minMs, double maxMs) =>
        CameraExposureScale.ToSlider(exposureMs, minMs, maxMs);

    private static string FormatExposure(double milliseconds) => CameraExposureScale.Format(milliseconds);

    partial void OnWhiteBalanceSupportedChanged(bool value) =>
        OnPropertyChanged(nameof(WhiteBalanceSupportText));

    partial void OnOverexposureHighlightEnabledChanged(bool value) =>
        Presenter.SetOverexposureHighlight(value);

    partial void OnWhiteBalanceCheckedChanged(bool value)
    {
        if (_syncing || !value) return;
        var camera = _session.Camera;
        if (camera?.Controls is not { SupportsWhiteBalance: true } controls)
        {
            WhiteBalanceRunStatus = "Не запущен: камера не поддерживает авто-ББ";
            return;
        }

        try
        {
            controls.WhiteBalanceOnce();
            WhiteBalanceRunStatus = "Вызов AwbOnce отправлен; камера не сообщает, применён ли результат";
            _logger?.LogInformation("One-shot white balance requested for camera {CameraName}", camera.Info.Name);
        }
        catch (Exception ex)
        {
            WhiteBalanceRunStatus = "Ошибка запуска авто-ББ: " + ex.Message;
            _logger?.LogWarning(ex, "One-shot white balance failed");
        }
    }

    partial void OnGainChanged(double value)
    {
        if (_syncing || _session.Camera?.Controls is not { } c || !GainSupported) return;
        c.Gain = (ushort)Math.Round(value);
    }

    private bool CanRecord() => IsOpen && (IsRecording || (!IsEdfCapturing && !IsEdfCountdownActive && !IsHdrCapturing && !IsEdfPreprocessing && !IsEdfSaving && Ffmpeg.IsAvailable));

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

    private bool CanSnapshot() => IsOpen && !IsEdfCapturing && !IsEdfCountdownActive && !IsHdrCapturing &&
        (!GlareSuppressionEnabled || CanCaptureHdr());

    [RelayCommand(CanExecute = nameof(CanSnapshot))]
    private async Task Snapshot()
    {
        if (GlareSuppressionEnabled)
            await CaptureHdr();
        else
            SaveCurrentFrame();
    }

    private bool CanCaptureHdr()
    {
        if (!IsOpen || IsHdrCapturing || IsRecording || IsEdfCapturing || IsEdfCountdownActive ||
            IsEdfPreprocessing || IsEdfSaving) return false;
        ICameraImageControls? controls = _session.Camera?.Controls;
        return controls is not null && controls.ExposureTimeRange.Max > 0;
    }

    [RelayCommand(CanExecute = nameof(CanCaptureHdr))]
    private async Task CaptureHdr()
    {
        ICamera? camera = _session.Camera;
        ICameraImageControls? controls = camera?.Controls;
        if (camera is null || controls is null)
        {
            Warning = "HDR требует открытой камеры с ручным управлением выдержкой.";
            return;
        }

        Warning = null;
        bool previousAutoExposure = controls.AutoExposure;
        uint previousExposureUs = controls.ExposureTimeUs;
        ushort previousGain = controls.Gain;
        (uint Min, uint Max) exposureRange = controls.ExposureTimeRange;
        if (exposureRange.Max < exposureRange.Min || exposureRange.Max == 0)
        {
            Warning = "Камера не сообщает допустимый диапазон выдержки для HDR.";
            return;
        }
        uint minExposureUs = Math.Max(1u, exposureRange.Min);
        uint baseExposureUs = Math.Clamp(previousExposureUs, minExposureUs, exposureRange.Max);
        uint shortExposureUs = (uint)Math.Clamp(Math.Round(baseExposureUs / 4.0), minExposureUs, exposureRange.Max);
        uint[] exposures = new[] { shortExposureUs, baseExposureUs }.Distinct().ToArray();
        if (exposures.Length < 2)
        {
            Warning = "Текущая выдержка слишком близка к нижнему пределу камеры: нельзя получить кадр с выдержкой 1/4×.";
            return;
        }
        ushort fixedGain = previousGain;
        double hdrK = HdrTestK;
        double hdrX = HdrTestX;
        double hdrMinK = hdrK * HdrHighlightFusion.MinimumKRatio;

        IsHdrCapturing = true;
        RefreshEdfCaptureState();
        var captured = new List<HdrCapturedFrame>(exposures.Length);
        var frameCaptureDurationsMs = new List<double>(exposures.Length);
        var pairCaptureTimer = Stopwatch.StartNew();
        double pairCaptureDurationMs = 0;
        double fusionDurationMs = 0;
        try
        {
            controls.AutoExposure = false;
            _syncing = true;
            AutoExposure = false;
            _syncing = false;

            for (int index = 0; index < exposures.Length; index++)
            {
                uint exposureUs = exposures[index];
                controls.ExposureTimeUs = exposureUs;
                _syncing = true;
                ExposureMs = exposureUs / 1000.0;
                ExposureSliderValue = ExposureToSlider(ExposureMs, ExposureMinMs, ExposureMaxMs);
                _syncing = false;
                Status = $"HDR: кадр {index + 1}/{exposures.Length}, выдержка {exposureUs / 1000.0:0.###} мс, усиление {fixedGain}%…";
                await Task.Delay(250);
                var frameTimer = Stopwatch.StartNew();
                HdrCapturedFrame frame = await Task.Run(() => CaptureHdrSourceFrame(fixedGain, exposureUs));
                frameTimer.Stop();
                frameCaptureDurationsMs.Add(frameTimer.Elapsed.TotalMilliseconds);
                if (captured.Count > 0 && (frame.Width != captured[0].Width || frame.Height != captured[0].Height ||
                                           frame.Format != captured[0].Format))
                    throw new InvalidOperationException("Разрешение или формат кадров изменился во время HDR-съёмки.");
                captured.Add(frame);
            }

            pairCaptureTimer.Stop();
            pairCaptureDurationMs = pairCaptureTimer.Elapsed.TotalMilliseconds;
            var fusionTimer = Stopwatch.StartNew();
            HdrExposureFrame shortFrame = new(captured[0].Width, captured[0].Height, captured[0].Format,
                captured[0].Stride, captured[0].GainPercent, captured[0].ExposureTimeUs, captured[0].Pixels);
            HdrCapturedFrame baseSource = captured[1];
            HdrExposureFrame baseFrame = new(baseSource.Width, baseSource.Height, baseSource.Format,
                baseSource.Stride, baseSource.GainPercent, baseSource.ExposureTimeUs, baseSource.Pixels);
            HdrFusionResult result = await Task.Run(() => HdrHighlightFusion.Merge(baseFrame, shortFrame, hdrK, hdrX));
            BitmapSource bitmap = CreateHdrBitmap(result);
            bitmap.Freeze();
            fusionTimer.Stop();
            fusionDurationMs = fusionTimer.Elapsed.TotalMilliseconds;
            HdrCapturedFrame source = captured[exposures.Length / 2];
            string exposureLabel = string.Join(" / ", exposures.Select(value =>
                $"{(value / 1000.0).ToString("0.###", CultureInfo.CurrentCulture)} мс"));
            CalibrationLookup calibration = FindCalibrationLookup(result.Width, result.Height,
                CurrentObjectiveMagnification, null, CalibrationCameraIdentity(camera));
            string path = Path.GetFullPath(Path.Combine(ActiveCaptureDirectory(),
                $"HDR_Result_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png"));
            var metadata = new ImageDocumentMetadata
            {
                ImageWidth = result.Width,
                ImageHeight = result.Height,
                ObjectiveMagnification = CurrentObjectiveMagnification,
                MicrometersPerPixelX = calibration.Scale?.MicrometersPerPixelX,
                MicrometersPerPixelY = calibration.Scale?.MicrometersPerPixelY,
                CalibrationScaleIsAuthoritative = true,
                ProcessingDescription = $"HDR highlight merge: (Ia + {hdrX.ToString("0.00", CultureInfo.InvariantCulture)}×Ib)×K; " +
                    $"X={hdrX.ToString("0.00", CultureInfo.InvariantCulture)}; K={hdrK.ToString("0.00", CultureInfo.InvariantCulture)}; " +
                    $"minimum K in highlights={hdrMinK.ToString("0.00", CultureInfo.InvariantCulture)}; " +
                    $"exposures (short/base)={exposureLabel}; fixed gain={fixedGain}%.",
                CalibrationKey = calibration.Key,
                Camera = new CameraSettingsSnapshot(SelectedCamera?.Provider, camera.Info.Id, camera.Info.Name,
                    source.Width, source.Height, source.Format, source.Timestamp, false,
                    baseExposureUs / 1000.0, fixedGain),
            };
            string frameTimesLabel = string.Join(" / ", frameCaptureDurationsMs.Select(value =>
                value.ToString("0", CultureInfo.CurrentCulture) + " мс"));
            string captureTiming = $"Захват пары: {pairCaptureDurationMs.ToString("0", CultureInfo.CurrentCulture)} мс " +
                $"(получение кадров: {frameTimesLabel}); слияние: {fusionDurationMs.ToString("0", CultureInfo.CurrentCulture)} мс.";
            var tab = new SnapshotTab(path, bitmap, metadata)
            {
                ShowProcessingDetails = true,
                ProcessingSummary = $"Пробное HDR-снижение бликов: выдержки {exposureLabel}; усиление не менялось ({fixedGain}%). " +
                    $"Слияние (Ia+{hdrX:0.00}×Ib)×K, базовый K={hdrK:0.00}; минимальный K в светах={hdrMinK:0.00}. " +
                    captureTiming,
            };
            WorkspaceTabs.Add(tab);
            SelectedWorkspaceTab = tab;
            OnPropertyChanged(nameof(SelectedImageInfo));
            Status = $"HDR готов: выдержки {exposureLabel}, усиление {fixedGain}%. {captureTiming}";
            RecordSessionEvent("hdr", Status);
        }
        catch (Exception ex)
        {
            Warning = "HDR-съёмка не завершена: " + ex.Message;
            Status = Warning;
        }
        finally
        {
            try
            {
                if (ReferenceEquals(_session.Camera, camera))
                {
                    controls.Gain = previousGain;
                    controls.ExposureTimeUs = previousExposureUs;
                    controls.AutoExposure = previousAutoExposure;
                    LoadControls();
                }
            }
            catch (Exception ex)
            {
                Warning = "HDR завершён, но исходные настройки камеры не восстановлены: " + ex.Message;
            }
            _syncing = false;
            IsHdrCapturing = false;
            RefreshEdfCaptureState();
        }
    }

    private HdrCapturedFrame CaptureHdrSourceFrame(ushort gain, uint exposureUs)
    {
        using FrameLease lease = _session.CapturePhotoFrame();
        Frame frame = lease.Frame;
        int bytes = checked(frame.Stride * frame.Height);
        var pixels = new byte[bytes];
        Buffer.BlockCopy(frame.Data, 0, pixels, 0, bytes);
        return new HdrCapturedFrame(frame.Width, frame.Height, frame.Format,
            frame.Stride, gain, exposureUs, pixels, frame.Timestamp);
    }

    private static BitmapSource CreateHdrBitmap(HdrFusionResult result)
    {
        System.Windows.Media.PixelFormat format = result.Format switch
        {
            MicroLab.Core.PixelFormat.Gray8 => System.Windows.Media.PixelFormats.Gray8,
            MicroLab.Core.PixelFormat.Bgr24 => System.Windows.Media.PixelFormats.Bgr24,
            _ => System.Windows.Media.PixelFormats.Bgr32,
        };
        return BitmapSource.Create(result.Width, result.Height, 96, 96, format,
            null, result.Pixels, result.Stride);
    }

    private bool CanToggleEdfCapture() => IsOpen && !IsHdrCapturing &&
        (IsEdfCapturing || IsEdfCountdownActive || (!IsRecording && !IsEdfPreprocessing && !IsEdfSaving));

    [RelayCommand(CanExecute = nameof(CanToggleEdfCapture))]
    private void ToggleEdfCapture()
    {
        if (IsEdfCountdownActive)
        {
            _edfCountdownCancellation?.Cancel();
            return;
        }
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

        _ = RunEdfCountdownAsync(camera, resolution);
    }

    private async Task RunEdfCountdownAsync(ICamera camera, Resolution resolution)
    {
        var cancellation = new CancellationTokenSource();
        _edfCountdownCancellation = cancellation;
        IsEdfCountdownActive = true;
        OnPropertyChanged(nameof(IsEdfHudVisible));
        OnPropertyChanged(nameof(EdfHudText));
        OnPropertyChanged(nameof(EdfHudFontSize));
        RefreshEdfCaptureState();

        try
        {
            for (int value = _preferences.EdfCountdownCount; value >= 1; value--)
            {
                if (!ReferenceEquals(camera, _session.Camera) || camera.CurrentResolution != resolution)
                {
                    Status = "EDF-отсчёт отменён: камера или разрешение изменились.";
                    return;
                }
                EdfCountdownValue = value;
                OnPropertyChanged(nameof(EdfHudText));
                OnPropertyChanged(nameof(EdfCaptureButtonText));
                await Task.Delay(_preferences.EdfCountdownIntervalMs, cancellation.Token);
            }

            if (!ReferenceEquals(camera, _session.Camera) || camera.CurrentResolution != resolution)
            {
                Status = "EDF-отсчёт отменён: камера или разрешение изменились.";
                return;
            }

            IsEdfCountdownActive = false;
            EdfCountdownValue = 0;
            OnPropertyChanged(nameof(IsEdfHudVisible));
            OnPropertyChanged(nameof(EdfHudText));
            StartEdfCapture(camera, resolution);
        }
        catch (OperationCanceledException)
        {
            Status = "Запуск EDF отменён.";
        }
        catch (Exception ex)
        {
            Warning = "Не удалось начать EDF-захват: " + ex.Message;
            Status = Warning;
        }
        finally
        {
            IsEdfCountdownActive = false;
            EdfCountdownValue = 0;
            if (ReferenceEquals(_edfCountdownCancellation, cancellation))
                _edfCountdownCancellation = null;
            cancellation.Dispose();
            OnPropertyChanged(nameof(IsEdfHudVisible));
            OnPropertyChanged(nameof(EdfHudText));
            RefreshEdfCaptureState();
        }
    }

    private void StartEdfCapture(ICamera camera, Resolution resolution)
    {
        bool highResolution = EdfCaptureProfile.IsHighResolution(resolution.Width, resolution.Height, camera.Info.Resolutions);
        int maxFrames = highResolution ? _preferences.EdfMaxFramesHigh : _preferences.EdfMaxFramesLow;
        int intervalMs = highResolution ? _preferences.EdfIntervalHighMs : _preferences.EdfIntervalLowMs;
        string resolutionClass = highResolution ? "высокое" : "низкое";
        _edfGlareFusionActive = false;
        _edfSkipNextExposureFrame = false;
        _edfPendingBaseFrame = null;
        if (_edfGlareFusionActive)
        {
            ICameraImageControls? controls = camera.Controls;
            if (controls is null || controls.ExposureTimeRange.Max == 0)
                throw new InvalidOperationException("Подавление бликов в EDF требует камеры с ручной выдержкой.");
            _edfExposureControls = controls;
            _edfPreviousAutoExposure = controls.AutoExposure;
            _edfPreviousExposureUs = controls.ExposureTimeUs;
            _edfBaseExposureUs = Math.Clamp(_edfPreviousExposureUs,
                Math.Max(1u, controls.ExposureTimeRange.Min), controls.ExposureTimeRange.Max);
            _edfShortExposureUs = (uint)Math.Clamp(Math.Round(_edfBaseExposureUs / 4.0),
                Math.Max(1u, controls.ExposureTimeRange.Min), controls.ExposureTimeRange.Max);
            if (_edfShortExposureUs >= _edfBaseExposureUs)
            {
                _edfExposureControls = null;
                throw new InvalidOperationException("Текущая выдержка слишком мала для короткого кадра 1/4×.");
            }
            _edfFixedGain = controls.Gain;
            controls.AutoExposure = false;
            controls.ExposureTimeUs = _edfBaseExposureUs;
            _syncing = true;
            AutoExposure = false;
            ExposureMs = _edfBaseExposureUs / 1000.0;
            ExposureSliderValue = ExposureToSlider(ExposureMs, ExposureMinMs, ExposureMaxMs);
            _syncing = false;
        }
        else
        {
            _edfExposureControls = null;
        }

        CalibrationLookup captureCalibration = FindCalibrationLookup(
            resolution.Width, resolution.Height, CurrentObjectiveMagnification, null, CalibrationCameraIdentity(camera));
        lock (_edfCaptureGate)
        {
            _edfCapturedFrames.Clear();
            _edfBufferedBytes = 0;
            _edfLastSequence = -1;
            _edfLastCapturedAt = DateTimeOffset.MinValue;
            _edfCaptureInterval = TimeSpan.FromMilliseconds(intervalMs);
            _edfCaptureMaxFrames = maxFrames;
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
        OnPropertyChanged(nameof(IsEdfHudVisible));
        OnPropertyChanged(nameof(EdfHudText));
        OnPropertyChanged(nameof(EdfCaptureProgress));
        OnPropertyChanged(nameof(EdfCapturedFrames));
        Status = $"EDF-захват начат: {resolution.Width}×{resolution.Height}, {resolutionClass} разрешение, " +
            $"не больше {maxFrames} кадров, задержка {intervalMs} мс." +
            (_edfGlareFusionActive
                ? $" Подавление бликов включено: на каждый кадр стека снимается пара {_edfBaseExposureUs / 1000.0:0.###}/{_edfShortExposureUs / 1000.0:0.###} мс при усилении {_edfFixedGain}%."
                : string.Empty);
        if (_preferences.EdfShowDebugInfo)
            RecordSessionEvent("edf", Status);
        RefreshEdfCaptureState();
    }

    private static ShineFrame ToShineFrame(EdfFrameData frame)
    {
        ShinePixelFormat format = frame.Format switch
        {
            MicroLab.Core.PixelFormat.Bgr32 => ShinePixelFormat.Bgr32,
            MicroLab.Core.PixelFormat.Bgr24 => ShinePixelFormat.Bgr24,
            MicroLab.Core.PixelFormat.Gray8 => ShinePixelFormat.Gray8,
            _ => throw new InvalidOperationException($"Формат кадра {frame.Format} не поддерживается ShineStacker.Sharp."),
        };
        return new ShineFrame(frame.Width, frame.Height, frame.Stride, format, frame.Pixels);
    }

    private bool CanPreprocessEdf() => !IsHdrCapturing && !IsEdfCapturing && !IsEdfSaving && !IsEdfPreprocessing && EdfCapturedFrameCount > 0;

    [RelayCommand(CanExecute = nameof(CanPreprocessEdf))]
    private async Task PreprocessEdf()
    {
        IReadOnlyList<EdfFrameData> frames = EdfCapturedFrames;
        if (frames.Count == 0) return;

        IsEdfPreprocessing = true;
        OnPropertyChanged(nameof(EdfPreprocessButtonText));
        RefreshEdfCaptureState();
        Status = $"Сборка EDF-стека ShineStacker: {frames.Count} кадров…";
        var overallTimer = Stopwatch.StartNew();
        try
        {
            MicroLab.Imaging.EdfFrameSelection? selection = null;
            IReadOnlyList<EdfFrameData> chosen = frames;
            EdfProcessingStageTiming selectionTiming;
            if (ExcludeCoincidentEdfFrames)
            {
                var selectionTimer = Stopwatch.StartNew();
                selection = await Task.Run(() => MicroLab.Imaging.EdfFrameSelector.Select(frames));
                selectionTimer.Stop();
                if (selection.Frames.Count < 2 && frames.Count >= 2)
                    throw new InvalidOperationException(
                        "После исключения совпадающих кадров осталось меньше двух разных кадров. " +
                        "Снимите флажок «Отбор кадров» или поверните фокус сильнее во время захвата.");
                chosen = selection.Frames;
                selectionTiming = new EdfProcessingStageTiming(
                    $"Отбор совпадающих кадров: {frames.Count} → {chosen.Count}",
                    selectionTimer.Elapsed.TotalMilliseconds);
            }
            else
            {
                selectionTiming = new EdfProcessingStageTiming("Отбор совпадающих кадров выключен", 0);
            }
            string selectionNote = selection is null ? "Отбор кадров выключен. " : selection.Summary + " ";

            EdfStackImage image;
            using var cancellation = new CancellationTokenSource();
            var progressWindow = new EdfProgressWindow(cancellation.Cancel);
            if (Application.Current.MainWindow is { } progressOwner)
                progressWindow.Owner = progressOwner;
            progressWindow.Show();
            var progress = new Progress<ShineProgress>(progressWindow.UpdateProgress);
            var runnerTimer = Stopwatch.StartNew();
            try
            {
                ShineStackerResult result = await ShineStackerEngine.StackAsync(
                    chosen.Select(ToShineFrame).ToArray(), progress, cancellation.Token);
                image = new EdfStackImage(result.Width, result.Height, MicroLab.Core.PixelFormat.Bgr24,
                    result.Stride, result.Pixels, result.FrameCount, result.FramesUsed, result.ReferenceFrameIndex)
                {
                    MethodName = result.EngineName,
                    Displacements = result.Displacements.Select(item =>
                        new MicroLab.Imaging.EdfFrameDisplacement(item.FrameIndex, item.X, item.Y)).ToArray(),
                    StageTimings = result.StageTimings
                        .Select(timing => new EdfProcessingStageTiming(timing.Stage, timing.DurationMilliseconds))
                        .ToArray(),
                };
            }
            finally
            {
                if (progressWindow.IsVisible) progressWindow.Close();
            }
            runnerTimer.Stop();
            image = image with
            {
                StageTimings = image.StageTimings.Append(new EdfProcessingStageTiming(
                    "Полный вызов ShineStacker.Sharp",
                    runnerTimer.Elapsed.TotalMilliseconds)).ToArray(),
            };
            Status = $"{image.MethodName}: {selectionNote}Использовано {image.FramesUsed}. " +
                $"Результат {image.Width}×{image.Height}.";

            overallTimer.Stop();
            image = image with
            {
                FrameCount = frames.Count,
                StageTimings = new[] { selectionTiming }.Concat(image.StageTimings).Append(new EdfProcessingStageTiming(
                    "Общее время обработки в MicroLab", overallTimer.Elapsed.TotalMilliseconds)).ToArray(),
            };
            LastEdfPreprocessingReport = null;
            LastEdfStackedImage = image;
            OnPropertyChanged(nameof(LastEdfPreprocessingReport));
            OnPropertyChanged(nameof(LastEdfStackedImage));

            AddEdfResultTab(image, frames);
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
        string processingDescription =
            $"EDF focus stack; method={result.MethodName}; captured={result.FrameCount}; used={result.FramesUsed}; " +
            $"input={source.Width}×{source.Height}; output={result.Width}×{result.Height}; " +
            $"zoom={(_edfZoomMagnification > 0 ? _edfZoomMagnification : source.ZoomMagnification).ToString("G", CultureInfo.InvariantCulture)}×; " +
            $"front lens={source.FrontLensMagnification.ToString("G", CultureInfo.InvariantCulture)}×.";
        var metadata = new ImageDocumentMetadata
        {
            ImageWidth = result.Width,
            ImageHeight = result.Height,
            ObjectiveMagnification = _edfZoomMagnification > 0 ? _edfZoomMagnification : source.ZoomMagnification,
            MicrometersPerPixelX = _edfCaptureCalibrationScale?.MicrometersPerPixelX,
            MicrometersPerPixelY = _edfCaptureCalibrationScale?.MicrometersPerPixelY,
            CalibrationScaleIsAuthoritative = true,
            ProcessingDescription = processingDescription,
            CalibrationKey = outputCalibrationKey,
            Camera = new CameraSettingsSnapshot(null, _edfCaptureCameraId, _edfCaptureCameraName,
                source.Width, source.Height, source.Format, source.Timestamp, null, null, null),
        };

        string fileName = $"EDF_Result_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png";
        string directory = ActiveCaptureDirectory();
        string path = Path.GetFullPath(Path.Combine(directory, fileName));
        string scaleLabel = _edfCaptureCalibrationScale is { } scale
            ? $"Калибровка сохранена от исходного изображения: {scale.MicrometersPerPixelX.ToString("G6", CultureInfo.CurrentCulture)} × " +
              $"{scale.MicrometersPerPixelY.ToString("G6", CultureInfo.CurrentCulture)} мкм/пиксель; " +
              "масштаб физического пикселя не пересчитан по размерам выходного снимка."
            : "Калибровка исходного разрешения не задана; автоматический пересчёт по выходному размеру отключён.";
        var tab = new SnapshotTab(path, bitmap, metadata)
        {
            ProcessingSummary = $"{processingDescription} {scaleLabel}" +
                (_preferences.EdfShowDebugInfo
                    ? " Замеры относятся к одному прогону; длительности вложенных стадий/действий пересекаются и не суммируются."
                    : ""),
            ProcessingStageTimings = _preferences.EdfShowDebugInfo ? result.StageTimings : [],
            ShowProcessingDetails = _preferences.EdfShowDebugInfo,
        };
        if (IsEdfDisplacementCurveVisible && result.Displacements.Count > 1)
        {
            MeasurementPoint[] vertices = result.Displacements.OrderBy(item => item.FrameIndex)
                .Select(item => new MeasurementPoint(
                    (result.Width * 0.5 + item.X) / result.Width,
                    (result.Height * 0.5 + item.Y) / result.Height)).ToArray();
            tab.Measurements.Add(new PolylineMeasurement(Guid.NewGuid(), vertices, 0)
            {
                IsDisplacementCurve = true,
            });
        }
        WorkspaceTabs.Add(tab);
        SelectedWorkspaceTab = tab;
        OnPropertyChanged(nameof(SelectedImageInfo));
        return tab;
    }

    private string ActiveCaptureDirectory()
    {
        if (_sessionService.IsActive && _sessionService.Current is { } current &&
            !string.IsNullOrWhiteSpace(current.Record.Folder))
            return current.Record.Folder;
        return string.IsNullOrWhiteSpace(_preferences.SessionDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            : _preferences.SessionDirectory;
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
        if (_edfExposureControls is { } exposureControls)
        {
            exposureControls.ExposureTimeUs = _edfPreviousExposureUs;
            exposureControls.AutoExposure = _edfPreviousAutoExposure;
            _syncing = true;
            AutoExposure = _edfPreviousAutoExposure;
            ExposureMs = _edfPreviousExposureUs / 1000.0;
            ExposureSliderValue = ExposureToSlider(ExposureMs, ExposureMinMs, ExposureMaxMs);
            Gain = _edfFixedGain;
            _syncing = false;
            _edfExposureControls = null;
        }
        _edfGlareFusionActive = false;
        _edfPendingBaseFrame = null;
        IsEdfCapturing = false;
        EdfCapturedFrameCount = count;
        OnPropertyChanged(nameof(EdfCapturedFrames));
        string stopSummary = reason ?? $"EDF-захват остановлен: {count} кадров, {bytes / (1024.0 * 1024.0):0.0} МиБ.";
        if (_preferences.EdfShowDebugInfo)
        {
            stopSummary += $" Отладка: буфер {bytes / (1024.0 * 1024.0):0.0} МиБ, кадров {count}.";
            RecordSessionEvent("edf", stopSummary);
        }
        if (frames.Length > 0)
        {
            IsEdfSaving = true;
            Status = stopSummary + " Автоматически сохраняю исходный стек…";
            RefreshEdfCaptureState();
            string parentDirectory = Path.Combine(ActiveCaptureDirectory(), "EDF_Stacks");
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

    public void DiscardIdleEdfStackFrames()
    {
        if (IsEdfCapturing || IsEdfSaving) return;
        lock (_edfCaptureGate)
        {
            _edfCapturedFrames.Clear();
            _edfBufferedBytes = 0;
            _edfLastSequence = -1;
            _edfLastCapturedAt = DateTimeOffset.MinValue;
        }
        EdfCapturedFrameCount = 0;
        LastEdfStackPath = null;
        OnPropertyChanged(nameof(LastEdfStackPath));
        OnPropertyChanged(nameof(EdfCapturedFrames));
        RefreshEdfCaptureState();
    }

    private void OnEdfGlareFrameArrived(ICamera camera, Frame frame)
    {
        EdfCapturedFrame? baseFrame = null;
        EdfCapturedFrame? shortFrame = null;
        bool setShortExposure = false;
        bool setBaseExposure = false;
        lock (_edfCaptureGate)
        {
            if (!_edfCaptureActive || !ReferenceEquals(camera, _edfCaptureCamera)) return;
            if (_edfCaptureResolution is not { } expected || frame.Width != expected.Width || frame.Height != expected.Height)
                return;
            if (_edfSkipNextExposureFrame)
            {
                _edfSkipNextExposureFrame = false;
                return;
            }
            if (frame.Sequence == _edfLastSequence) return;

            if (_edfPendingBaseFrame is null)
            {
                if (frame.Timestamp - _edfLastCapturedAt < _edfCaptureInterval) return;
                int length = checked(frame.Stride * frame.Height);
                byte[] pixels = new byte[length];
                Buffer.BlockCopy(frame.Data, 0, pixels, 0, length);
                _edfPendingBaseFrame = new EdfCapturedFrame(frame.Width, frame.Height, frame.Format,
                    frame.Stride, frame.Sequence, frame.Timestamp, pixels);
                _edfSkipNextExposureFrame = true;
                setShortExposure = true;
            }
            else
            {
                baseFrame = _edfPendingBaseFrame;
                int length = checked(frame.Stride * frame.Height);
                byte[] pixels = new byte[length];
                Buffer.BlockCopy(frame.Data, 0, pixels, 0, length);
                shortFrame = new EdfCapturedFrame(frame.Width, frame.Height, frame.Format,
                    frame.Stride, frame.Sequence, frame.Timestamp, pixels);
                _edfPendingBaseFrame = null;
                _edfSkipNextExposureFrame = true;
                setBaseExposure = true;
            }
            _edfLastSequence = frame.Sequence;
        }

        if (setShortExposure)
        {
            if (_edfExposureControls is { } controls) controls.ExposureTimeUs = _edfShortExposureUs;
            return;
        }
        if (setBaseExposure && _edfExposureControls is { } restoreControls)
            restoreControls.ExposureTimeUs = _edfBaseExposureUs;
        if (baseFrame is null || shortFrame is null) return;

        try
        {
            HdrFusionResult merged = HdrExposureFusion.Merge([
                new HdrExposureFrame(baseFrame.Width, baseFrame.Height, baseFrame.Format, baseFrame.Stride,
                    _edfFixedGain, _edfBaseExposureUs, baseFrame.Pixels),
                new HdrExposureFrame(shortFrame.Width, shortFrame.Height, shortFrame.Format, shortFrame.Stride,
                    _edfFixedGain, _edfShortExposureUs, shortFrame.Pixels),
            ]);
            long byteCount = merged.Pixels.Length;
            int capturedCount;
            lock (_edfCaptureGate)
            {
                if (!_edfCaptureActive || !ReferenceEquals(camera, _edfCaptureCamera)) return;
                var admission = EdfCaptureLimits.Admit(_edfBufferedBytes, byteCount,
                    _edfCapturedFrames.Count, _edfCaptureMaxFrames);
                if (!admission.Accept)
                {
                    App.Current.Dispatcher.BeginInvoke(() => StopEdfCapture(admission.StopReason));
                    return;
                }
                _edfCapturedFrames.Add(new EdfFrameData(merged.Width, merged.Height, merged.Format,
                    merged.Stride, shortFrame.Sequence, shortFrame.Timestamp, _edfZoomMagnification,
                    _edfFrontLensMagnification, merged.Pixels));
                _edfBufferedBytes += byteCount;
                _edfLastCapturedAt = shortFrame.Timestamp;
                capturedCount = _edfCapturedFrames.Count;
            }
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                if (!IsEdfCapturing) return;
                EdfCapturedFrameCount = capturedCount;
                OnPropertyChanged(nameof(IsEdfHudVisible));
                OnPropertyChanged(nameof(EdfHudText));
                OnPropertyChanged(nameof(EdfCaptureProgress));
                PreprocessEdfCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(EdfPreprocessButtonText));
                OnPropertyChanged(nameof(EdfCapturedFrames));
                OnPropertyChanged(nameof(EdfCaptureButtonText));
                OnPropertyChanged(nameof(EdfCaptureButtonToolTip));
            });
        }
        catch (Exception ex)
        {
            App.Current.Dispatcher.BeginInvoke(() => StopEdfCapture("EDF-захват остановлен: слияние пары экспозиций не удалось. " + ex.Message));
        }
    }

    private void OnEdfFrameArrived(object? sender, EventArgs e)
    {
        if (sender is not ICamera camera) return;
        using FrameLease? lease = camera.AcquireLatestFrame();
        if (lease is null) return;
        Frame frame = lease.Frame;
        if (_edfGlareFusionActive)
        {
            OnEdfGlareFrameArrived(camera, frame);
            return;
        }
        bool stopForResolution = false;
        bool stopForMemory = false;
        bool ignoreStaleFrame = false;
        string? memoryStopReason = null;
        int capturedCount = 0;

        lock (_edfCaptureGate)
        {
            if (!_edfCaptureActive || !ReferenceEquals(camera, _edfCaptureCamera)) return;
            if (_edfCaptureResolution is not { } expected ||
                frame.Width != expected.Width || frame.Height != expected.Height)
            {
                if (_edfCapturedFrames.Count == 0)
                    ignoreStaleFrame = true;
                else
                {
                    stopForResolution = true;
                    _edfCaptureActive = false;
                }
            }
            else if (frame.Sequence == _edfLastSequence ||
                     frame.Timestamp - _edfLastCapturedAt < _edfCaptureInterval)
            {
                return;
            }
            else
            {
                long byteCount = checked((long)frame.Stride * frame.Height);
                var admission = EdfCaptureLimits.Admit(
                    _edfBufferedBytes, byteCount, _edfCapturedFrames.Count, _edfCaptureMaxFrames);
                if (!admission.Accept)
                {
                    stopForMemory = true;
                    memoryStopReason = admission.StopReason;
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

        if (ignoreStaleFrame) return;
        if (stopForResolution || stopForMemory)
        {
            App.Current.Dispatcher.BeginInvoke(() => StopEdfCapture(stopForResolution
                ? "EDF-захват остановлен: разрешение кадра изменилось. Буфер сохранён."
                : memoryStopReason));
            return;
        }
        if (capturedCount > 0)
        {
            App.Current.Dispatcher.BeginInvoke(() =>
            {
                if (!IsEdfCapturing) return;
                EdfCapturedFrameCount = capturedCount;
                OnPropertyChanged(nameof(IsEdfHudVisible));
                OnPropertyChanged(nameof(EdfHudText));
                OnPropertyChanged(nameof(EdfCaptureProgress));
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
        DeleteEdfRawFilesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(EdfCaptureButtonText));
        OnPropertyChanged(nameof(EdfCaptureButtonToolTip));
        OnPropertyChanged(nameof(EdfPreprocessButtonText));
        OnPropertyChanged(nameof(IsEdfHudVisible));
        OnPropertyChanged(nameof(EdfHudText));
        OnPropertyChanged(nameof(EdfHudFontSize));
        OnPropertyChanged(nameof(EdfCaptureProgress));
        OnPropertyChanged(nameof(HdrCaptureButtonText));
        OnPropertyChanged(nameof(CanChangeResolution));
        OnPropertyChanged(nameof(CanChangeCamera));
        OnPropertyChanged(nameof(CanChangeCameraOrientation));
        OnPropertyChanged(nameof(CanChangeCameraControls));
        OnPropertyChanged(nameof(CanOpenEdfSettings));
        ToggleEdfCaptureCommand.NotifyCanExecuteChanged();
        PreprocessEdfCommand.NotifyCanExecuteChanged();
        ToggleRecordCommand.NotifyCanExecuteChanged();
        SnapshotCommand.NotifyCanExecuteChanged();
        CaptureHdrCommand.NotifyCanExecuteChanged();
        OpenCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    private void ApplySettings()
    {
        var s = _session.Settings;
        s.Codec = SelectedCodec.Codec;
        s.OutputDirectory = _preferences.VideoDirectoryIsCustom ? OutputDirectory : ActiveCaptureDirectory();
        s.SnapshotDirectory = ActiveCaptureDirectory();
        s.RecordFps = double.TryParse(FpsText.Replace(',', '.'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var f) && f > 0 ? f : 0;
    }

    private void UpdateCurrentTabResolutionInfo()
    {
        if (SelectedWorkspaceTab is SnapshotTab snapshot)
        {
            FrameInfo = $"Фото: {snapshot.Image.PixelWidth}×{snapshot.Image.PixelHeight} px";
            return;
        }
        if (SelectedWorkspaceTab is not LivePreviewTab || _session.Camera is not { } cam)
        {
            FrameInfo = string.Empty;
            return;
        }
        var r = cam.CurrentResolution;
        string orientation = CameraOrientationMark(_session.Orientation);
        FrameInfo = string.IsNullOrEmpty(orientation)
            ? $"Видео: {r?.Width}×{r?.Height} px   {cam.MeasuredFps:0.0} к/с   кадров: {cam.TotalFrames}"
            : $"Видео: {r?.Width}×{r?.Height} px   {orientation}   {cam.MeasuredFps:0.0} к/с   кадров: {cam.TotalFrames}";
    }

    private void Tick()
    {
        var cam = _session.Camera;
        if (cam is null)
        {
            FrameInfo = SelectedWorkspaceTab is SnapshotTab snapshot
                ? $"Фото: {snapshot.Image.PixelWidth}×{snapshot.Image.PixelHeight} px"
                : string.Empty;
            return;
        }
        UpdateCurrentTabResolutionInfo();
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
            _syncing = true;
            Resolutions.Clear();
            foreach (var resolution in e.Camera.Info.Resolutions.Distinct().OrderBy(r => r.Area).ThenBy(r => r.Width))
                Resolutions.Add(resolution);
            SelectedCamera = e.Camera.Info;
            SelectedResolution = e.Camera.CurrentResolution;
            SelectedPhotoResolution = ResolvePhotoResolution(e.Camera.Info, _preferences.PhotoResolution) ?? e.Camera.CurrentResolution;
            _session.Settings.PhotoResolution = SelectedPhotoResolution;
            _syncing = false;
            LoadControls();
            ApplyStartupCameraControls();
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

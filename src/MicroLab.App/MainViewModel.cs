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
using MicroLab.Session;
using MicroLab.Methods.Abstractions;
using MicroLab.Hardware.Abstractions;

using MicroLab.Measurement;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;

namespace MicroLab.App;

public sealed record CodecItem(VideoCodec Codec, string Name)
{
    public override string ToString() => Name;
}

public sealed record MeasurementResultRow(string Figure, string Values, string Details);

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly CaptureSession _session;
    private readonly ICalibrationService _calibrationService;
    private readonly DispatcherTimer _timer;
    private AppPreferences _preferences;
    private readonly AccessControlStore _accessControl;
    private readonly AuthenticatedIdentity _identity;
    private string _preferencesOwnerId;
    private string? _environmentOwnerName;
    private readonly ILogger<MainViewModel>? _logger;
    private IReadOnlyList<CalibrationRecordModel> _calibrationRecords = Array.Empty<CalibrationRecordModel>();
    private WorkspaceTab? _trackedViewportTab;
    private WorkspaceTab? _resultsTab;
    private bool _syncing;
    private bool _disposed;

    public MainViewModel(CaptureSession session, ICalibrationService calibrationService, SessionService sessionService,
        IMethodCatalog methodCatalog, IHardwareActionAdapter hardwareActionAdapter, AccessControlStore accessControl,
        AuthenticatedIdentity identity, ILogger<MainViewModel>? logger = null)
    {
        _session = session;
        _calibrationService = calibrationService;
        _sessionService = sessionService;
        _methodCatalog = methodCatalog;
        _hardwareActionAdapter = hardwareActionAdapter;
        _accessControl = accessControl;
        _identity = identity;
        _preferencesOwnerId = identity.Id;
        _logger = logger;
        _preferences = AppPreferences.Load(identity.Id, importLegacySettings: identity.Role == AccessRole.Admin);
        _duplicateLinearDimensionsInPixels = _preferences.DuplicateLinearDimensionsInPixels;
        LoadRecentFiles();
        _calibrationRecords = CalibrationStore.Load();
        _calibrationService.ReplaceRecords(_calibrationRecords);
        foreach (double magnification in _preferences.FrontLensMagnifications)
            FrontLensMagnifications.Add(magnification);
        _currentObjectiveMagnification = _preferences.CurrentObjectiveMagnification;
        _currentFrontLensMagnification = _preferences.SelectedFrontLensMagnification;
        _excludeCoincidentEdfFrames = _preferences.ExcludeCoincidentEdfFrames;
        RefreshPreviewMagnifications();
        _session.Settings.SnapshotDirectory = _preferences.SessionDirectory;
        _session.Settings.SnapshotPrefix = _preferences.SnapshotPrefix;
        _session.Settings.OutputDirectory = _preferences.VideoDirectory;
        _session.Settings.VideoResolution = _preferences.VideoResolution;
        _session.Settings.PhotoResolution = _preferences.PhotoResolution;
        _selectedPhotoResolution = _preferences.PhotoResolution;
        _session.SetOrientation(SavedCameraOrientation());
        _session.CameraFaulted += OnCameraFaulted;
        _session.CameraReconnected += OnCameraReconnected;
        _session.ReconnectingChanged += OnReconnectingChanged;
        _session.ReconnectAttemptFailed += OnReconnectAttemptFailed;
        Presenter = new FramePresenter();
        Presenter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FramePresenter.Source))
                OnPropertyChanged(nameof(MiniPreviewSource));
        };
        WorkspaceTabs = [new LivePreviewTab()];
        _selectedWorkspaceTab = WorkspaceTabs[0];
        _trackedViewportTab = WorkspaceTabs[0];
        _resultsTab = WorkspaceTabs[0];
        _resultsTab.Measurements.CollectionChanged += OnMeasurementResultsCollectionChanged;
        WorkspaceTabs[0].PropertyChanged += OnTrackedViewportTabPropertyChanged;
        RefreshMeasurementResultRows();
        Codecs = [.. Enum.GetValues<VideoCodec>().Select(c => new CodecItem(c, c.DisplayName()))];
        _selectedCodec = Codecs.First(c => c.Codec == _preferences.RecordingCodec);
        _fpsText = _preferences.RecordingFps.ToString("0.##", CultureInfo.InvariantCulture);
        _session.Settings.Codec = _selectedCodec.Codec;
        _session.Settings.RecordFps = _preferences.RecordingFps;
        _outputDirectory = _preferences.VideoDirectory;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
        _timer.Start();
        if (!Ffmpeg.IsAvailable)
            Warning = "ffmpeg не найден: запись видео недоступна. Установите: winget install Gyan.FFmpeg";
        RefreshCameras();
    }

    public FramePresenter Presenter { get; }
    public ObservableCollection<WorkspaceTab> WorkspaceTabs { get; } = [];
    public ObservableCollection<RecentFileEntry> RecentFiles { get; } = [];
    public bool HasRecentFiles => RecentFiles.Count > 0;
    public ObservableCollection<CameraInfo> Cameras { get; } = [];
    public ObservableCollection<Resolution> Resolutions { get; } = [];
    public ObservableCollection<double> PreviewMagnifications { get; } = [];
    public ObservableCollection<double> FrontLensMagnifications { get; } = [];
    public ObservableCollection<MeasurementResultRow> MeasurementResultRows { get; } = [];
    public bool HasMeasurementResults => MeasurementResultRows.Count > 0;
    public IReadOnlyList<CodecItem> Codecs { get; }

    [ObservableProperty] private CameraInfo? _selectedCamera;
    [ObservableProperty] private Resolution? _selectedResolution;
    [ObservableProperty] private WorkspaceTab? _selectedWorkspaceTab;
    [ObservableProperty] private double _currentObjectiveMagnification = 4.0;
    [ObservableProperty] private double _currentFrontLensMagnification = 1.0;
    [ObservableProperty] private bool _isLineMeasurementMode;
    [ObservableProperty] private bool _isCircleMeasurementMode;
    [ObservableProperty] private bool _isEllipseMeasurementMode;
    [ObservableProperty] private bool _isFreeContourMeasurementMode;
    [ObservableProperty] private bool _isRectangleMeasurementMode;
    [ObservableProperty] private bool _isPolylineMeasurementMode;
    [ObservableProperty] private bool _isResultsPanelOpen = true;
    [ObservableProperty] private CodecItem _selectedCodec;
    [ObservableProperty] private string _outputDirectory;
    [ObservableProperty] private string _fpsText = "0";
    [ObservableProperty] private string _status = "Камера не открыта";
    [ObservableProperty] private string _frameInfo = "";
    [ObservableProperty] private Resolution? _selectedPhotoResolution;
    [ObservableProperty] private string? _warning;
    [ObservableProperty] private string _recordInfo = "";

    [ObservableProperty] private bool _autoExposure;
    [ObservableProperty] private double _tone;
    [ObservableProperty] private double _saturation = 100;
    [ObservableProperty] private double _brightness;
    [ObservableProperty] private double _contrast = 100;
    [ObservableProperty] private double _gamma = 1;
    [ObservableProperty] private double _exposureMs;
    [ObservableProperty] private double _exposureSliderValue;
    [ObservableProperty] private double _exposureMinMs;
    [ObservableProperty] private double _exposureMaxMs = 1000;
    [ObservableProperty] private double _gain = 100;
    [ObservableProperty] private double _gainMin = 100;
    [ObservableProperty] private double _gainMax = 100;
    [ObservableProperty] private bool _gainSupported;
    [ObservableProperty] private bool _whiteBalanceSupported;
    [ObservableProperty] private bool _whiteBalanceChecked;
    [ObservableProperty] private bool _overexposureHighlightEnabled;
    [ObservableProperty] private string _whiteBalanceRunStatus = "Не запускался";
    [ObservableProperty] private bool _cameraTestOverlayVisible;
    [ObservableProperty] private bool _deleteEdfAllSessions;

    public bool IsOpen => _session.Camera is not null;
    public string SampleDescription
    {
        get => (SelectedWorkspaceTab as SnapshotTab)?.Metadata?.SampleDescription ?? string.Empty;
        set
        {
            if (SelectedWorkspaceTab is not SnapshotTab snapshot) return;
            string description = value ?? string.Empty;
            ImageDocumentMetadata metadata = snapshot.Metadata ?? CreateImageDocumentMetadata(
                snapshot.Path, snapshot, snapshot.Image.PixelWidth, snapshot.Image.PixelHeight, frame: null);
            if (string.Equals(metadata.SampleDescription, description, StringComparison.Ordinal)) return;
            metadata.SampleDescription = description;
            snapshot.Metadata = metadata;
            try { ImageSidecarStore.Save(snapshot.Path, metadata); }
            catch (Exception ex) { Warning = "Не удалось сохранить описание образца: " + ex.Message; }
            OnPropertyChanged();
        }
    }
    public string Conclusion
    {
        get => (SelectedWorkspaceTab as SnapshotTab)?.Metadata?.Conclusion ?? string.Empty;
        set
        {
            if (SelectedWorkspaceTab is not SnapshotTab snapshot) return;
            string conclusion = value ?? string.Empty;
            ImageDocumentMetadata metadata = snapshot.Metadata ?? CreateImageDocumentMetadata(
                snapshot.Path, snapshot, snapshot.Image.PixelWidth, snapshot.Image.PixelHeight, frame: null);
            if (string.Equals(metadata.Conclusion, conclusion, StringComparison.Ordinal)) return;
            metadata.Conclusion = conclusion;
            snapshot.Metadata = metadata;
            try { ImageSidecarStore.Save(snapshot.Path, metadata); }
            catch (Exception ex) { Warning = "Не удалось сохранить заключение: " + ex.Message; }
            OnPropertyChanged();
        }
    }
    public bool CanGenerateMeasurementReport => SelectedWorkspaceTab is SnapshotTab;
    public string WhiteBalanceSupportText => WhiteBalanceSupported ? "Да" : "Нет";
    public bool IsStereoMicroscope => true;
    public bool IsRecording => _session.IsRecording;
    public bool CanChangeCamera => !IsRecording && !IsEdfCapturing && !IsEdfCountdownActive && !IsHdrCapturing && !IsEdfSaving;
    public bool CanChangeCameraOrientation => !IsRecording && !IsEdfCapturing && !IsEdfCountdownActive && !IsHdrCapturing && !IsEdfSaving;
    public bool CanChangeResolution => IsOpen && !IsRecording && !IsEdfCapturing && !IsEdfCountdownActive && !IsHdrCapturing && !IsEdfSaving;
    public bool CanChangeCameraControls => IsOpen && !IsHdrCapturing && !IsEdfCapturing && !IsEdfCountdownActive && !IsEdfSaving;
    public bool CanOpenEdfSettings => IsOpen && !IsEdfCountdownActive && !IsHdrCapturing;
    public string ExposureDisplayText => FormatExposure(ExposureMs);
    public string ToneLabel => $"Тон, °: {Tone:0}";
    public string SaturationLabel => $"Насыщенность, %: {Saturation:0}";
    public string BrightnessLabel => $"Яркость: {Brightness:0}";
    public string ContrastLabel => $"Контраст, %: {Contrast:0}";
    public string GammaLabel => $"Гамма-коррекция: {Gamma:0.0}";
    public bool IsSnapshotSelected => SelectedWorkspaceTab is SnapshotTab;
    public MeasurementToolKind ActiveMeasurementTool =>
        IsLineMeasurementMode ? MeasurementToolKind.Line :
        IsCircleMeasurementMode ? MeasurementToolKind.Circle :
        IsEllipseMeasurementMode ? MeasurementToolKind.Ellipse :
        IsFreeContourMeasurementMode ? MeasurementToolKind.FreeContour :
        IsRectangleMeasurementMode ? MeasurementToolKind.Rectangle :
        IsPolylineMeasurementMode ? MeasurementToolKind.Polyline : MeasurementToolKind.None;
    public bool HasMeasurementOverlay => SelectedWorkspaceTab is { } tab &&
        (tab.Measurements.Count > 0 || tab.ScaleBarVisible);
    public string SelectedImageInfo => SelectedWorkspaceTab is SnapshotTab snapshot
        ? $"{Path.GetFileName(snapshot.Path)}    {snapshot.Image.PixelWidth} × {snapshot.Image.PixelHeight} px    {snapshot.ZoomFactor:P1}"
        : "";
    public ImageSource? MiniPreviewSource => SelectedWorkspaceTab is SnapshotTab snapshot
        ? snapshot.DisplayImage
        : Presenter.Source;
    public Rect MiniViewportRect => SelectedWorkspaceTab?.ViewportRect ?? new Rect(0, 0, 1, 1);
    public double CurrentMicrometersPerPixel => ToUniformScale(GetCurrentCalibrationLookup().Scale);
    [ObservableProperty] private bool _diagnosticsPanelVisible;
    [ObservableProperty] private bool _duplicateLinearDimensionsInPixels = true;
    [ObservableProperty] private bool _showCalibrationDiagnostics = true;
    [ObservableProperty] private bool _showCameraDiagnostics = true;

    public string MeasurementCalibrationDiagnostics
    {
        get
        {
            CalibrationLookup lookup = GetCurrentCalibrationLookup();
            var size = GetMeasurementImageSize();
            string resolution = size is { } dimensions ? $"{dimensions.Width}×{dimensions.Height} px" : "нет кадра";
            string scale = lookup.Scale is { } resolvedScale
                ? $"X={resolvedScale.MicrometersPerPixelX.ToString("G17", CultureInfo.InvariantCulture)}; Y={resolvedScale.MicrometersPerPixelY.ToString("G17", CultureInfo.InvariantCulture)} мкм/px"
                : "null";
            string key = lookup.Key is { } resolvedKey
                ? $"CameraId={resolvedKey.CameraId}; Objective={resolvedKey.ObjectiveMagnification.ToString("G17", CultureInfo.InvariantCulture)}×; FrontLens={resolvedKey.FrontLensMagnification.ToString("G17", CultureInfo.InvariantCulture)}×; CMount={resolvedKey.CMountMagnification?.ToString("G17", CultureInfo.InvariantCulture) ?? "null"}; Resolution={resolvedKey.Width}×{resolvedKey.Height}"
                : "null";
            string referenceKey = lookup.ReferenceKey is { } resolvedReferenceKey
                ? $"CameraId={resolvedReferenceKey.CameraId}; Objective={resolvedReferenceKey.ObjectiveMagnification.ToString("G17", CultureInfo.InvariantCulture)}×; FrontLens={resolvedReferenceKey.FrontLensMagnification.ToString("G17", CultureInfo.InvariantCulture)}×; CMount={resolvedReferenceKey.CMountMagnification?.ToString("G17", CultureInfo.InvariantCulture) ?? "null"}; Resolution={resolvedReferenceKey.Width}×{resolvedReferenceKey.Height}"
                : "null (точная запись или источник не передан)";
            return $"Разрешение изображения: {resolution}\nlookup.Status: {lookup.Status?.ToString() ?? "null"}\nlookup.Scale: {scale}\nlookup.Key: {key}\nlookup.ReferenceKey: {referenceKey}";
        }
    }
    public string MeasurementCalibrationRecordsDiagnostics
    {
        get
        {
            CalibrationLookup lookup = GetCurrentCalibrationLookup();
            if (lookup.Key is not { } activeKey) return "Активный ключ не определён.";
            CalibrationRecord[] candidates = _calibrationRecords
                .Where(record => record.Key.CameraId == activeKey.CameraId &&
                    record.Key.Width == activeKey.Width && record.Key.Height == activeKey.Height &&
                    record.Key.CMountMagnification == activeKey.CMountMagnification)
                .OrderBy(record => Math.Abs(record.Key.ObjectiveMagnification - activeKey.ObjectiveMagnification) +
                    Math.Abs(record.Key.FrontLensMagnification - activeKey.FrontLensMagnification))
                .ThenBy(record => record.Source == CalibrationSource.Measured ? 0 : 1)
                .ToArray();
            if (candidates.Length == 0) return "В CalibrationStore нет записей для этой камеры, геометрии кадра и C-mount.";
            return string.Join("\n", candidates.Select(record =>
                $"{(record.Key == activeKey ? "[ТОЧНЫЙ КЛЮЧ] " : "")}zoom={record.Key.ObjectiveMagnification.ToString("G", CultureInfo.InvariantCulture)}×; lens={record.Key.FrontLensMagnification.ToString("G", CultureInfo.InvariantCulture)}×; {record.Source}; X={record.MicrometersPerPixelX.ToString("G17", CultureInfo.InvariantCulture)}; Y={record.MicrometersPerPixelY.ToString("G17", CultureInfo.InvariantCulture)}; ref={record.ReferenceKey?.Width.ToString() ?? "null"}×{record.ReferenceKey?.Height.ToString() ?? ""}"));
        }
    }
    public bool CanMeasureLine => CurrentMicrometersPerPixel > 0;
    public bool CanSelectCalibrationReference => SelectedWorkspaceTab is SnapshotTab;
    public int MeasurementSignificantDigits => _preferences.MeasurementSignificantDigits;
    public Color MeasurementLineColor => ParseColorHex(_preferences.MeasurementLineColorHex);
    public double ScaleBarLengthMicrometers => _preferences.ScaleBarLengthMicrometers;
    public string LineMeasurementToolTip
    {
        get
        {
            CalibrationLookup lookup = GetCurrentCalibrationLookup();
            if (lookup.Status == CalibrationValidityStatus.CroppedFrameRequiresCalibration)
                return "Кадр обрезан или имеет другое соотношение сторон; перенос калибровки запрещён. Выполните отдельную калибровку этого режима.";
            if (lookup.Status == CalibrationValidityStatus.ReferenceSelectionRequired)
                return "Для этого разрешения нет калибровки-опоры. Выберите режим с отдельной калибровкой или откалибруйте текущую комбинацию разрешения и зума.";
            if (lookup.Status == CalibrationValidityStatus.UnsupportedResolution)
                return "Разрешение не поддерживается камерой и не может быть откалибровано как текущий режим.";
            if (lookup.Scale is null)
                return $"Выполните калибровку по линейке с делениями 1 мм для зума {CurrentObjectiveMagnification:0.##}× и фронтальной линзы {CurrentFrontLensMagnification:0.##}×.";
            if (lookup.Scale is not null && ToUniformScale(lookup.Scale) <= 0)
                return "Калибровка содержит разные масштабы X/Y; измерения сейчас требуют одинакового масштаба по обеим осям.";
            if (ToUniformScale(lookup.Scale) <= 0)
                return $"Сначала откалибруйте зум {CurrentObjectiveMagnification:0.##}× для этой камеры.";
            if (lookup.Status == CalibrationValidityStatus.CalculatedFromReference)
                return "Используется вычисленная калибровка: масштаб рассчитан от выбранной опорной записи с учётом зума, фронтальной линзы, C-mount и разрешения.";
            return "Нарисуйте линию: нажмите левую кнопку в начале, отпустите в конце.";
        }
    }

    private readonly record struct CalibrationLookup(
        CalibrationScale? Scale, CalibrationKey? Key, CalibrationValidityStatus? Status,
        CalibrationKey? ReferenceKey = null);

    private CalibrationLookup GetCurrentCalibrationLookup()
    {
        if (SelectedWorkspaceTab is SnapshotTab snapshot)
        {
            double objective = snapshot.Metadata is { ObjectiveMagnification: > 0 } metadata
                ? metadata.ObjectiveMagnification : CurrentObjectiveMagnification;
            return FindCalibrationLookup(snapshot.Image.PixelWidth, snapshot.Image.PixelHeight,
                objective, snapshot.Metadata, snapshot.Metadata?.CalibrationKey?.CameraId ?? snapshot.Metadata?.Camera?.DeviceId);
        }

        using var lease = _session.Camera?.AcquireLatestFrame();
        if (lease is null) return default;
        var frame = lease.Frame;
        return FindCalibrationLookup(frame.Width, frame.Height, CurrentObjectiveMagnification,
            null, GetCalibrationCameraId());
    }

    private (int Width, int Height)? GetMeasurementImageSize()
    {
        if (SelectedWorkspaceTab is SnapshotTab snapshot)
            return (snapshot.Image.PixelWidth, snapshot.Image.PixelHeight);
        using var lease = _session.Camera?.AcquireLatestFrame();
        return lease is null ? null : (lease.Frame.Width, lease.Frame.Height);
    }

    private CalibrationLookup FindCalibrationLookup(int width, int height, double objective,
        ImageDocumentMetadata? imageMetadata, string? cameraId, CalibrationKey? referenceKey = null)
    {
        bool forceReference = referenceKey is not null;
        referenceKey ??= imageMetadata?.CalibrationReferenceKey;
        var resolution = new CalibrationResolution(width, height);
        if (!forceReference && imageMetadata?.CalibrationKey is { } savedKey &&
            imageMetadata.MicrometersPerPixelX is { } savedX &&
            imageMetadata.MicrometersPerPixelY is { } savedY &&
            double.IsFinite(savedX) && savedX > 0 && double.IsFinite(savedY) && savedY > 0)
        {
            var embeddedScale = new CalibrationScale(savedX, savedY);
            var savedScale = _calibrationService.GetScaleForImage(savedKey, embeddedScale, resolution);
            if (savedScale is not null)
                return new CalibrationLookup(savedScale, savedKey, CalibrationValidityStatus.Valid,
                    imageMetadata.CalibrationReferenceKey);
        }
        if (referenceKey is null && imageMetadata?.CalibrationScaleIsAuthoritative == true)
            return default;

        cameraId ??= GetCalibrationCameraId();
        if (string.IsNullOrWhiteSpace(cameraId)) return default;

        CameraInfo? cameraInfo = _session.Camera?.Info is { } active &&
            (active.Id == cameraId || _session.Camera is ICameraIdentity activeIdentity && activeIdentity.SerialNumber == cameraId)
            ? active
            : Cameras.FirstOrDefault(camera => camera.Id == cameraId);
        var supported = cameraInfo?.Resolutions
            .Where(item => item.Width > 0 && item.Height > 0)
            .Select(item => new CalibrationResolution(item.Width, item.Height))
            .Distinct()
            .ToList() ?? [];
        if (supported.Count == 0) supported.Add(resolution);
        else if (!supported.Contains(resolution))
            return new CalibrationLookup(null, null, CalibrationValidityStatus.UnsupportedResolution);

        double? cMountMagnification = imageMetadata?.CalibrationKey?.CMountMagnification ?? _preferences.CMountMagnification;
        double frontLensMagnification = imageMetadata?.CalibrationKey?.FrontLensMagnification ?? CurrentFrontLensMagnification;
        var context = new OpticalSystemContext(cameraId, objective, cMountMagnification,
            supported, frontLensMagnification);
        var validation = _calibrationService.Validate(context, resolution, referenceKey);
        CalibrationScale? scale = validation.IsValid
            ? _calibrationService.GetScaleForCurrentMode(context, resolution)
            : null;
        CalibrationKey? key = scale is null ? null : context.CreateKey(resolution);
        return new CalibrationLookup(scale, key, validation.Status, validation.ReferenceKey ?? referenceKey);
    }

    private static double ToUniformScale(CalibrationScale? scale)
    {
        if (scale is null) return 0;
        double x = scale.MicrometersPerPixelX;
        double y = scale.MicrometersPerPixelY;
        double tolerance = Math.Max(x, y) * 1e-9;
        return Math.Abs(x - y) <= tolerance ? (x + y) / 2 : 0;
    }

    private void NotifyCalibrationState()
    {
        OnPropertyChanged(nameof(CurrentMicrometersPerPixel));
        OnPropertyChanged(nameof(MeasurementCalibrationDiagnostics));
        OnPropertyChanged(nameof(MeasurementCalibrationRecordsDiagnostics));
        OnPropertyChanged(nameof(CanMeasureLine));
        OnPropertyChanged(nameof(LineMeasurementToolTip));
        if (!CanMeasureLine)
        {
            IsLineMeasurementMode = false;
            IsCircleMeasurementMode = false;
            IsEllipseMeasurementMode = false;
            IsFreeContourMeasurementMode = false;
            IsRectangleMeasurementMode = false;
            IsPolylineMeasurementMode = false;
        }
    }

    partial void OnIsLineMeasurementModeChanged(bool value)
    {
        if (value)
        {
            IsCircleMeasurementMode = false;
            IsEllipseMeasurementMode = false;
            IsFreeContourMeasurementMode = false;
            IsRectangleMeasurementMode = false;
            IsPolylineMeasurementMode = false;
        }
        OnPropertyChanged(nameof(ActiveMeasurementTool));
    }

    partial void OnIsCircleMeasurementModeChanged(bool value)
    {
        if (value)
        {
            IsLineMeasurementMode = false;
            IsEllipseMeasurementMode = false;
            IsFreeContourMeasurementMode = false;
            IsRectangleMeasurementMode = false;
            IsPolylineMeasurementMode = false;
        }
        OnPropertyChanged(nameof(ActiveMeasurementTool));
    }

    partial void OnIsEllipseMeasurementModeChanged(bool value)
    {
        if (value)
        {
            IsLineMeasurementMode = false;
            IsCircleMeasurementMode = false;
            IsFreeContourMeasurementMode = false;
            IsRectangleMeasurementMode = false;
            IsPolylineMeasurementMode = false;
        }
        OnPropertyChanged(nameof(ActiveMeasurementTool));
    }

    partial void OnIsFreeContourMeasurementModeChanged(bool value)
    {
        if (value)
        {
            IsLineMeasurementMode = false;
            IsCircleMeasurementMode = false;
            IsEllipseMeasurementMode = false;
            IsRectangleMeasurementMode = false;
            IsPolylineMeasurementMode = false;
        }
        OnPropertyChanged(nameof(ActiveMeasurementTool));
    }

    partial void OnIsRectangleMeasurementModeChanged(bool value)
    {
        if (value)
        {
            IsLineMeasurementMode = false;
            IsCircleMeasurementMode = false;
            IsEllipseMeasurementMode = false;
            IsFreeContourMeasurementMode = false;
            IsPolylineMeasurementMode = false;
        }
        OnPropertyChanged(nameof(ActiveMeasurementTool));
    }

    partial void OnIsPolylineMeasurementModeChanged(bool value)
    {
        if (value)
        {
            IsLineMeasurementMode = false;
            IsCircleMeasurementMode = false;
            IsEllipseMeasurementMode = false;
            IsFreeContourMeasurementMode = false;
            IsRectangleMeasurementMode = false;
        }
        OnPropertyChanged(nameof(ActiveMeasurementTool));
    }

    partial void OnCurrentObjectiveMagnificationChanged(double value)
    {
        if (IsEdfCapturing && value != _edfZoomMagnification)
            StopEdfCapture("EDF-захват остановлен: изменилось увеличение зума.");
        _preferences.CurrentObjectiveMagnification = value;
        _preferences.Save();
        NotifyCalibrationState();
    }

    partial void OnCurrentFrontLensMagnificationChanged(double value)
    {
        if (!FrontLensMagnifications.Contains(value)) return;
        if (IsEdfCapturing && Math.Abs(value - _edfFrontLensMagnification) >= 1e-9)
            StopEdfCapture("EDF-захват остановлен: изменилась фронтальная линза.");
        _preferences.SelectedFrontLensMagnification = value;
        _preferences.Save();
        NotifyCalibrationState();
    }

    private void RefreshPreviewMagnifications()
    {
        PreviewMagnifications.Clear();
        IEnumerable<double> available = _preferences.StereoMagnifications;
        foreach (double value in available.Distinct().Order()) PreviewMagnifications.Add(value);
        if (PreviewMagnifications.Count > 0 && !PreviewMagnifications.Contains(CurrentObjectiveMagnification))
            CurrentObjectiveMagnification = PreviewMagnifications[0];
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(CanChangeResolution));
        OnPropertyChanged(nameof(CanOpenEdfSettings));
        OnPropertyChanged(nameof(CanChangeCamera));
        OnPropertyChanged(nameof(CanChangeCameraControls));
        OpenCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
        ToggleEdfCaptureCommand.NotifyCanExecuteChanged();
        PreprocessEdfCommand.NotifyCanExecuteChanged();
        ToggleRecordCommand.NotifyCanExecuteChanged();
        SnapshotCommand.NotifyCanExecuteChanged();
        CaptureHdrCommand.NotifyCanExecuteChanged();
        NotifyCalibrationState();
    }

    [RelayCommand]
    private void RefreshCameras()
    {
        Cameras.Clear();
        try
        {
            foreach (var c in _session.FindCameras()) Cameras.Add(c);
        }
        catch (Exception ex)
        {
            Warning = "Ошибка поиска камер: " + ex.Message;
        }
        var preferredCamera = Cameras.FirstOrDefault(c =>
            c.Provider == _preferences.CameraProvider && c.Id == _preferences.CameraId);
        SelectedCamera = preferredCamera ?? Cameras.FirstOrDefault();
        if (Cameras.Count == 0) Status = "Камеры не найдены. Проверьте подключение и драйвер ToupTek (или запустите с --sim).";
        OpenCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedCameraChanged(CameraInfo? value)
    {
        OpenCommand.NotifyCanExecuteChanged();
        if (value is not null)
        {
            _preferences.CameraProvider = value.Provider;
            _preferences.CameraId = value.Id;
            _preferences.Save();
            if (!IsRecording) OpenCommand.Execute(null);
        }
    }

    public void OpenCameraFromSettings(CameraInfo? camera, Resolution? videoResolution, Resolution? photoResolution)
    {
        if (camera is null || IsRecording || IsEdfCapturing) return;
        if (videoResolution is { } video && camera.Resolutions.Contains(video))
            _session.Settings.VideoResolution = video;
        if (photoResolution is { } photo && camera.Resolutions.Contains(photo))
            _session.Settings.PhotoResolution = photo;

        if (SameCamera(SelectedCamera, camera))
        {
            if (!IsOpen)
            {
                OpenCommand.Execute(null);
            }
            else if (videoResolution is { } selectedVideo && selectedVideo != _session.Camera?.CurrentResolution)
            {
                _session.ChangeResolution(selectedVideo);
                _syncing = true;
                SelectedResolution = selectedVideo;
                _syncing = false;
            }
            return;
        }
        SelectedCamera = camera;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _edfCountdownCancellation?.Cancel();
        StopEdfCapture("EDF-захват остановлен при закрытии приложения.");
        try { _edfSaveTask?.GetAwaiter().GetResult(); }
        catch { /* сохранение уже сообщило об ошибке или приложение закрывается */ }
        if (IsSessionActive) EndSession();
        _session.CameraFaulted -= OnCameraFaulted;
        _session.CameraReconnected -= OnCameraReconnected;
        _session.ReconnectingChanged -= OnReconnectingChanged;
        _session.ReconnectAttemptFailed -= OnReconnectAttemptFailed;
        if (_resultsTab is not null)
            _resultsTab.Measurements.CollectionChanged -= OnMeasurementResultsCollectionChanged;
        Presenter.Dispose();
        _session.Dispose();
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MicroLab.Core;

namespace MicroLab.App;

public sealed partial class CameraSettingsDraft : ObservableObject
{
    private readonly Resolution? _savedVideoResolution;
    private readonly Resolution? _savedPhotoResolution;

    public CameraSettingsDraft(
        IReadOnlyList<CameraInfo> cameras,
        CameraInfo? selectedCamera,
        bool isCameraOpen,
        bool isRecording,
        Resolution? videoResolution,
        Resolution? photoResolution,
        bool autoExposureOnStartup,
        double exposureMs,
        double exposureMinMs,
        double exposureMaxMs,
        double gain,
        double gainMin,
        double gainMax,
        bool gainSupported,
        bool exposureSpecified,
        bool gainSpecified,
        bool rotate180,
        bool flipHorizontal,
        bool flipVertical,
        bool canChangeOrientation,
        IReadOnlyList<CodecItem> codecs,
        CodecItem selectedCodec,
        string recordFpsText)
    {
        foreach (var camera in cameras) Cameras.Add(camera);
        IsCameraOpen = isCameraOpen;
        IsRecording = isRecording;
        CanChangeOrientation = canChangeOrientation;
        Codecs = codecs;
        _selectedCodec = selectedCodec;
        _recordFpsText = recordFpsText;
        _savedVideoResolution = videoResolution;
        _savedPhotoResolution = photoResolution;
        _autoExposureOnStartup = autoExposureOnStartup;
        _exposureMinMs = Math.Max(exposureMinMs, 0.001);
        _exposureMaxMs = Math.Max(exposureMaxMs, _exposureMinMs + 0.001);
        _exposureMs = Math.Clamp(exposureMs, _exposureMinMs, _exposureMaxMs);
        _exposureSliderValue = CameraExposureScale.ToSlider(_exposureMs, _exposureMinMs, _exposureMaxMs);
        _gainMin = gainMin;
        _gainMax = gainMax > gainMin ? gainMax : gainMin + 1;
        _gain = Math.Clamp(gain, _gainMin, _gainMax);
        _gainSupported = gainSupported;
        ExposureSpecified = exposureSpecified;
        GainSpecified = gainSpecified;
        _rotate180 = rotate180;
        _flipHorizontal = flipHorizontal;
        _flipVertical = flipVertical;
        _selectedCamera = selectedCamera;
        UpdateResolutions(selectedCamera, videoResolution, photoResolution);
    }

    public ObservableCollection<CameraInfo> Cameras { get; } = [];
    public ObservableCollection<Resolution> Resolutions { get; } = [];
    public IReadOnlyList<CodecItem> Codecs { get; }
    public bool IsCameraOpen { get; private set; }
    public bool IsRecording { get; private set; }
    public bool CanChangeOrientation { get; private set; }
    public bool CanChangeCamera => !IsRecording;
    public bool CanChangeVideo => !IsRecording;
    public bool CanChangePhoto => SelectedCamera is not null && Resolutions.Count > 0;
    public bool CanOpenCamera => SelectedCamera is not null && !IsRecording;
    public bool CanCloseCamera => IsCameraOpen;
    public bool CanRefreshCameras => !IsRecording;

    [ObservableProperty] private CameraInfo? _selectedCamera;
    [ObservableProperty] private Resolution? _videoResolution;
    [ObservableProperty] private Resolution? _photoResolution;
    [ObservableProperty] private bool _autoExposureOnStartup;
    [ObservableProperty] private bool _testCamera;
    [ObservableProperty] private CodecItem _selectedCodec;
    [ObservableProperty] private string _recordFpsText;
    [ObservableProperty] private double _exposureSliderValue;
    [ObservableProperty] private double _exposureMs;
    [ObservableProperty] private double _exposureMinMs;
    [ObservableProperty] private double _exposureMaxMs;
    [ObservableProperty] private double _gain;
    [ObservableProperty] private double _gainMin;
    [ObservableProperty] private double _gainMax;
    [ObservableProperty] private bool _gainSupported;
    [ObservableProperty] private bool _rotate180;
    [ObservableProperty] private bool _flipHorizontal;
    [ObservableProperty] private bool _flipVertical;

    public FrameOrientation Orientation => new(Rotate180, FlipHorizontal, FlipVertical);
    public bool ManualSlidersEnabled => !AutoExposureOnStartup;
    public bool CanSetGain => ManualSlidersEnabled && GainSupported;
    public bool ExposureSpecified { get; private set; }
    public bool GainSpecified { get; private set; }
    public string ExposureDisplayText => CameraExposureScale.Format(ExposureMs);
    public string GainDisplayText => Gain.ToString("0", System.Globalization.CultureInfo.CurrentCulture);

    partial void OnAutoExposureOnStartupChanged(bool value)
    {
        if (!value)
        {
            ExposureSpecified = true;
            GainSpecified = true;
        }
        OnPropertyChanged(nameof(ManualSlidersEnabled));
        OnPropertyChanged(nameof(CanSetGain));
    }

    partial void OnGainSupportedChanged(bool value) => OnPropertyChanged(nameof(CanSetGain));

    partial void OnExposureMsChanged(double value) => OnPropertyChanged(nameof(ExposureDisplayText));

    partial void OnGainChanged(double value)
    {
        if (!_adjustingExposure) GainSpecified = true;
        OnPropertyChanged(nameof(GainDisplayText));
    }

    partial void OnExposureSliderValueChanged(double value)
    {
        if (_adjustingExposure) return;
        double exposure = CameraExposureScale.ToExposure(value, ExposureMinMs, ExposureMaxMs);
        exposure = Math.Clamp(CameraExposureScale.RoundToOneSignificantDigit(exposure), ExposureMinMs, ExposureMaxMs);
        ExposureSpecified = true;
        ExposureMs = exposure;
        double snapped = CameraExposureScale.ToSlider(exposure, ExposureMinMs, ExposureMaxMs);
        if (Math.Abs(value - snapped) > 0.01)
        {
            _adjustingExposure = true;
            ExposureSliderValue = snapped;
            _adjustingExposure = false;
        }
    }

    public void UseLiveRanges(double exposureMinMs, double exposureMaxMs, double gainMin, double gainMax, bool gainSupported)
    {
        ExposureMinMs = Math.Max(exposureMinMs, 0.001);
        ExposureMaxMs = Math.Max(exposureMaxMs, ExposureMinMs + 0.001);
        ExposureMs = Math.Clamp(ExposureMs, ExposureMinMs, ExposureMaxMs);
        _adjustingExposure = true;
        ExposureSliderValue = CameraExposureScale.ToSlider(ExposureMs, ExposureMinMs, ExposureMaxMs);
        _adjustingExposure = false;
        GainMin = gainMin;
        GainMax = gainMax > gainMin ? gainMax : gainMin + 1;
        GainSupported = gainSupported;
        _adjustingExposure = true;
        Gain = Math.Clamp(Gain, GainMin, GainMax);
        _adjustingExposure = false;
    }

    private bool _adjustingExposure;

    partial void OnSelectedCameraChanged(CameraInfo? value)
    {
        UpdateResolutions(value, _savedVideoResolution, _savedPhotoResolution);
        OnPropertyChanged(nameof(CanChangePhoto));
        OnPropertyChanged(nameof(CanOpenCamera));
    }

    public void UpdateCameras(IReadOnlyList<CameraInfo> cameras, CameraInfo? selectedCamera)
    {
        Cameras.Clear();
        foreach (var camera in cameras) Cameras.Add(camera);
        SelectedCamera = selectedCamera is null
            ? null
            : Cameras.FirstOrDefault(camera => SameCamera(camera, selectedCamera));
        OnPropertyChanged(nameof(CanChangePhoto));
        OnPropertyChanged(nameof(CanOpenCamera));
    }

    public void UpdateCameraState(bool isOpen, bool isRecording, bool canChangeOrientation)
    {
        IsCameraOpen = isOpen;
        IsRecording = isRecording;
        CanChangeOrientation = canChangeOrientation;
        OnPropertyChanged(nameof(IsCameraOpen));
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(CanChangeOrientation));
        OnPropertyChanged(nameof(CanChangeCamera));
        OnPropertyChanged(nameof(CanChangeVideo));
        OnPropertyChanged(nameof(CanOpenCamera));
        OnPropertyChanged(nameof(CanCloseCamera));
        OnPropertyChanged(nameof(CanRefreshCameras));
    }

    private void UpdateResolutions(CameraInfo? camera, Resolution? preferredVideo, Resolution? preferredPhoto)
    {
        Resolutions.Clear();
        if (camera is null)
        {
            VideoResolution = null;
            PhotoResolution = null;
            return;
        }

        foreach (var resolution in camera.Resolutions.Distinct().OrderBy(r => r.Area).ThenBy(r => r.Width))
            Resolutions.Add(resolution);

        Resolution? Find(Resolution? preferred) => preferred is { } r && Resolutions.Contains(r) ? r : null;
        Resolution? defaultVideo = Resolutions.Count == 0
            ? null
            : ResolutionPolicy.AtLeast(Resolutions,
                ResolutionPolicy.DefaultMinWidth, ResolutionPolicy.DefaultMinHeight, out _).FirstOrDefault();
        VideoResolution = Find(preferredVideo) ?? defaultVideo;
        PhotoResolution = Find(preferredPhoto) ?? VideoResolution;
    }

    private static bool SameCamera(CameraInfo left, CameraInfo right) =>
        left.Provider == right.Provider && left.Id == right.Id;
}

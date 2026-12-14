using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MicroLab.Core;

namespace MicroLab.App;

public sealed partial class OpticalSystemSettingsDraft : ObservableObject
{
    public OpticalSystemSettingsDraft(IReadOnlyList<CameraInfo> cameras, CameraInfo? selectedCamera,
        IEnumerable<ObjectiveProfile> objectives, double? cMountMagnification, bool isRecording,
        MicroscopeDesignType microscopeType, IEnumerable<int> stereoMagnifications,
        IEnumerable<double> frontLensMagnifications, double selectedFrontLensMagnification)
    {
        foreach (CameraInfo camera in cameras) Cameras.Add(camera);
        foreach (ObjectiveProfile objective in objectives) Objectives.Add(objective.Clone());
        foreach (int magnification in stereoMagnifications) StereoMagnifications.Add(new MagnificationOption(magnification));
        foreach (double magnification in frontLensMagnifications) FrontLensMagnifications.Add(new MagnificationOption(magnification));
        _selectedCamera = selectedCamera is null
            ? null
            : Cameras.FirstOrDefault(camera => SameCamera(camera, selectedCamera));
        _cMountMagnification = cMountMagnification;
        _microscopeType = microscopeType;
        _selectedFrontLensMagnification = selectedFrontLensMagnification;
        IsRecording = isRecording;
    }

    public bool IsRecording { get; }
    public bool CanChangeCamera => !IsRecording;
    public bool CanRefreshCameras => !IsRecording;
    public ObservableCollection<CameraInfo> Cameras { get; } = [];
    public ObservableCollection<ObjectiveProfile> Objectives { get; } = [];
    public ObservableCollection<MagnificationOption> StereoMagnifications { get; } = [];
    public ObservableCollection<MagnificationOption> FrontLensMagnifications { get; } = [];

    [ObservableProperty] private CameraInfo? _selectedCamera;
    [ObservableProperty] private double? _cMountMagnification;
    [ObservableProperty] private MicroscopeDesignType _microscopeType;
    [ObservableProperty] private double _selectedFrontLensMagnification = 1.0;

    public bool IsRevolverMicroscope
    {
        get => MicroscopeType == MicroscopeDesignType.Revolver;
        set { if (value) MicroscopeType = MicroscopeDesignType.Revolver; }
    }

    public bool IsStereoMicroscope
    {
        get => MicroscopeType == MicroscopeDesignType.Stereo;
        set { if (value) MicroscopeType = MicroscopeDesignType.Stereo; }
    }

    public string CameraName => SelectedCamera?.Name ?? "Камера не выбрана";
    public string CameraIdText => SelectedCamera is null
        ? "—"
        : $"{SelectedCamera.Provider} / {SelectedCamera.Id}";
    public string CameraColorMode => SelectedCamera is null
        ? "—"
        : SelectedCamera.IsMono ? "Монохромная" : "Цветная";
    public string CameraResolutions => SelectedCamera is null || SelectedCamera.Resolutions.Count == 0
        ? "Нет данных"
        : string.Join("; ", SelectedCamera.Resolutions.Select(resolution => resolution.ToString()));

    partial void OnSelectedCameraChanged(CameraInfo? value)
    {
        OnPropertyChanged(nameof(CameraName));
        OnPropertyChanged(nameof(CameraIdText));
        OnPropertyChanged(nameof(CameraColorMode));
        OnPropertyChanged(nameof(CameraResolutions));
    }

    partial void OnMicroscopeTypeChanged(MicroscopeDesignType value)
    {
        OnPropertyChanged(nameof(IsRevolverMicroscope));
        OnPropertyChanged(nameof(IsStereoMicroscope));
    }

    public void UpdateCameras(IReadOnlyList<CameraInfo> cameras, CameraInfo? preferred)
    {
        Cameras.Clear();
        foreach (CameraInfo camera in cameras) Cameras.Add(camera);
        SelectedCamera = preferred is null
            ? null
            : Cameras.FirstOrDefault(camera => SameCamera(camera, preferred));
    }

    private static bool SameCamera(CameraInfo left, CameraInfo right) =>
        left.Provider == right.Provider && left.Id == right.Id;
}

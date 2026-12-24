using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MicroLab.Core;

namespace MicroLab.App;

public sealed partial class OpticalSystemSettingsDraft : ObservableObject
{
    public OpticalSystemSettingsDraft(IReadOnlyList<CameraInfo> cameras, CameraInfo? selectedCamera,
        double? cMountMagnification, string microscopeModel, bool isRecording,
        IEnumerable<double> stereoMagnifications,
        IEnumerable<double> frontLensMagnifications, double selectedFrontLensMagnification)
    {
        foreach (CameraInfo camera in cameras) Cameras.Add(camera);
        foreach (double magnification in stereoMagnifications.Order()) StereoMagnifications.Add(new MagnificationOption(magnification));
        foreach (double magnification in frontLensMagnifications.Order()) FrontLensMagnifications.Add(new MagnificationOption(magnification));
        _selectedCamera = selectedCamera is null
            ? null
            : Cameras.FirstOrDefault(camera => SameCamera(camera, selectedCamera));
        _cMountMagnification = cMountMagnification;
        _microscopeModel = microscopeModel;
        _selectedFrontLensMagnification = selectedFrontLensMagnification;
        IsRecording = isRecording;
    }

    public bool IsRecording { get; }
    public bool CanChangeCamera => !IsRecording;
    public bool CanRefreshCameras => !IsRecording;
    public ObservableCollection<CameraInfo> Cameras { get; } = [];
    public ObservableCollection<MagnificationOption> StereoMagnifications { get; } = [];
    public ObservableCollection<MagnificationOption> FrontLensMagnifications { get; } = [];

    [ObservableProperty] private CameraInfo? _selectedCamera;
    [ObservableProperty] private double? _cMountMagnification;
    [ObservableProperty] private string _microscopeModel = string.Empty;
    [ObservableProperty] private double _selectedFrontLensMagnification = 1.0;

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

/// <summary>Редактируемая строка увеличения зума или фронтальной линзы.</summary>
public sealed partial class MagnificationOption : ObservableObject
{
    public MagnificationOption(double value) => _value = value;

    [ObservableProperty]
    private double _value;
}

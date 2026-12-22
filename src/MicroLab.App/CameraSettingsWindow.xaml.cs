using System.Windows;
using System.Windows.Controls.Primitives;

namespace MicroLab.App;

public partial class CameraSettingsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public CameraSettingsWindow(MainViewModel viewModel, CameraSettingsDraft settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        Settings = settings;
        DataContext = settings;
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CameraSettingsDraft.ExposureMs)
                or nameof(CameraSettingsDraft.Gain)
                or nameof(CameraSettingsDraft.AutoExposureOnStartup))
                _viewModel.PreviewCameraExposure(settings.AutoExposureOnStartup, settings.ExposureMs, settings.Gain);
            if (e.PropertyName == nameof(CameraSettingsDraft.TestCamera))
                _viewModel.CameraTestOverlayVisible = settings.TestCamera;
        };
        Loaded += (_, _) =>
        {
            if (Owner is null) return;
            Left = Owner.Left + 12;
            Top = Owner.Top + 12;
        };
    }

    public CameraSettingsDraft Settings { get; }

    private void RefreshCameras_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.RefreshCamerasCommand.Execute(null);
        Settings.UpdateCameras(_viewModel.Cameras.ToArray(), _viewModel.SelectedCamera);
        UpdateCameraState();
    }

    private void OpenCamera_Click(object sender, RoutedEventArgs e)
    {
        bool wasOpen = _viewModel.IsOpen;
        _viewModel.OpenCameraFromSettings(Settings.SelectedCamera, Settings.VideoResolution, Settings.PhotoResolution);
        if (!wasOpen && _viewModel.IsOpen)
            _viewModel.RememberCameraControlsForCancel();
        UpdateCameraState();
    }

    private void CloseCamera_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CloseCommand.Execute(null);
        UpdateCameraState();
    }

    private void UpdateCameraState()
    {
        Settings.UpdateCameraState(_viewModel.IsOpen, _viewModel.IsRecording, _viewModel.CanChangeCameraOrientation);
        if (_viewModel.TryGetCameraControlRanges(out double exposureMin, out double exposureMax,
                out double gainMin, out double gainMax, out bool gainSupported))
            Settings.UseLiveRanges(exposureMin, exposureMax, gainMin, gainMax, gainSupported);
    }

    private void Orientation_Click(object sender, RoutedEventArgs e)
    {
        if (!Settings.CanChangeOrientation || sender is not ToggleButton button) return;
        bool enabled = button.IsChecked == true;
        if (ReferenceEquals(button, Rotate180Button)) Settings.Rotate180 = enabled;
        else if (ReferenceEquals(button, FlipHorizontalButton)) Settings.FlipHorizontal = enabled;
        else if (ReferenceEquals(button, FlipVerticalButton)) Settings.FlipVertical = enabled;
        _viewModel.PreviewCameraOrientation(Settings.Orientation);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

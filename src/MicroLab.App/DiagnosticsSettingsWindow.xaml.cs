using System.Windows;

namespace MicroLab.App;

public partial class DiagnosticsSettingsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public DiagnosticsSettingsWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DiagnosticsPanelCheckBox.IsChecked = viewModel.DiagnosticsPanelVisible;
        CalibrationDiagnosticsCheckBox.IsChecked = viewModel.ShowCalibrationDiagnostics;
        CameraDiagnosticsCheckBox.IsChecked = viewModel.ShowCameraDiagnostics;
        CameraTestOverlayCheckBox.IsChecked = viewModel.CameraTestOverlayVisible;
        DuplicatePixelsCheckBox.IsChecked = viewModel.DuplicateLinearDimensionsInPixels;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.DiagnosticsPanelVisible = DiagnosticsPanelCheckBox.IsChecked == true;
        _viewModel.ShowCalibrationDiagnostics = CalibrationDiagnosticsCheckBox.IsChecked == true;
        _viewModel.ShowCameraDiagnostics = CameraDiagnosticsCheckBox.IsChecked == true;
        _viewModel.CameraTestOverlayVisible = CameraTestOverlayCheckBox.IsChecked == true;
        _viewModel.DuplicateLinearDimensionsInPixels = DuplicatePixelsCheckBox.IsChecked == true;
        DialogResult = true;
    }
}

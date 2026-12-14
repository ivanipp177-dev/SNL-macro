using System.Windows;
using System.Windows.Controls;

namespace MicroLab.App;

public partial class OpticalSystemSettingsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public OpticalSystemSettingsWindow(MainViewModel viewModel, OpticalSystemSettingsDraft settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        Settings = settings;
        DataContext = Settings;
        UpdateCameraDetails();
    }

    public OpticalSystemSettingsDraft Settings { get; }

    private void Camera_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCameraDetails();

    private void UpdateCameraDetails() =>
        CameraDetailsText.Text = _viewModel.GetOpticalCameraDetails(Settings.SelectedCamera);

    private void RefreshCameras_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.RefreshCamerasCommand.Execute(null);
        Settings.UpdateCameras(_viewModel.Cameras.ToArray(), _viewModel.SelectedCamera);
        UpdateCameraDetails();
    }

    private void AddObjective_Click(object sender, RoutedEventArgs e)
    {
        int magnification = 4;
        while (Settings.Objectives.Any(objective => objective.Magnification == magnification))
            magnification++;
        var objective = new ObjectiveProfile { Magnification = magnification };
        Settings.Objectives.Add(objective);
        ObjectivesGrid.SelectedItem = objective;
        ObjectivesGrid.ScrollIntoView(objective);
        ObjectivesGrid.BeginEdit();
    }

    private void RemoveObjective_Click(object sender, RoutedEventArgs e)
    {
        if (ObjectivesGrid.SelectedItem is ObjectiveProfile objective)
            Settings.Objectives.Remove(objective);
    }

    private void AddStereoMagnification_Click(object sender, RoutedEventArgs e)
    {
        int value = 1;
        while (Settings.StereoMagnifications.Any(item => Math.Abs(item.Value - value) < 1e-9)) value++;
        var option = new MagnificationOption(value);
        Settings.StereoMagnifications.Add(option);
        StereoMagnificationsGrid.SelectedItem = option;
        StereoMagnificationsGrid.ScrollIntoView(option);
        StereoMagnificationsGrid.BeginEdit();
    }

    private void RemoveStereoMagnification_Click(object sender, RoutedEventArgs e)
    {
        if (StereoMagnificationsGrid.SelectedItem is MagnificationOption option)
            Settings.StereoMagnifications.Remove(option);
    }

    private void AddFrontLens_Click(object sender, RoutedEventArgs e)
    {
        double value = 1.5;
        while (Settings.FrontLensMagnifications.Any(item => Math.Abs(item.Value - value) < 1e-9)) value += 0.25;
        var option = new MagnificationOption(value);
        Settings.FrontLensMagnifications.Add(option);
        FrontLensMagnificationsGrid.SelectedItem = option;
        FrontLensMagnificationsGrid.ScrollIntoView(option);
        FrontLensMagnificationsGrid.BeginEdit();
    }

    private void RemoveFrontLens_Click(object sender, RoutedEventArgs e)
    {
        if (FrontLensMagnificationsGrid.SelectedItem is not MagnificationOption option) return;
        FrontLensMagnificationsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        FrontLensMagnificationsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        bool removingSelected = Math.Abs(option.Value - Settings.SelectedFrontLensMagnification) < 1e-9;
        Settings.FrontLensMagnifications.Remove(option);
        if (removingSelected && Settings.FrontLensMagnifications.Count > 0)
            Settings.SelectedFrontLensMagnification = Settings.FrontLensMagnifications
                .FirstOrDefault(item => Math.Abs(item.Value - 1.0) < 1e-9)?.Value
                ?? Settings.FrontLensMagnifications[0].Value;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ObjectivesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        ObjectivesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        StereoMagnificationsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        StereoMagnificationsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        FrontLensMagnificationsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        FrontLensMagnificationsGrid.CommitEdit(DataGridEditingUnit.Row, true);

        string? error = ValidateSettings();
        if (error is not null)
        {
            MessageBox.Show(this, error, "Проверьте оптическую систему",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private string? ValidateSettings()
    {
        if (Settings.MicroscopeType == MicroscopeDesignType.Revolver)
        {
            if (Settings.Objectives.Count == 0)
                return "Добавьте хотя бы один объектив.";
            if (Settings.Objectives.Any(objective => objective.Magnification <= 0 ||
                (objective.NumericalAperture is { } na && (!double.IsFinite(na) || na <= 0)) ||
                (objective.WorkingDistanceMm is { } wd && (!double.IsFinite(wd) || wd <= 0))))
                return "Увеличение должно быть положительным; NA и WD должны быть положительными или пустыми.";
            if (Settings.Objectives.Select(objective => objective.Magnification).Distinct().Count() != Settings.Objectives.Count)
                return "Увеличения объективов должны быть уникальны.";
        }
        else
        {
            if (Settings.StereoMagnifications.Count == 0)
                return "Добавьте хотя бы одно значение увеличения зума.";
            if (Settings.StereoMagnifications.Any(item => !double.IsFinite(item.Value) || item.Value <= 0 ||
                item.Value > int.MaxValue || Math.Abs(item.Value - Math.Round(item.Value)) > 1e-9))
                return "Значения увеличения зума должны быть положительными целыми числами.";
            if (Settings.StereoMagnifications.Select(item => item.Value).Distinct().Count() != Settings.StereoMagnifications.Count)
                return "Значения увеличения зума должны быть уникальны.";
            if (Settings.FrontLensMagnifications.Count == 0)
                return "Добавьте хотя бы одно значение фронтальной линзы.";
            if (Settings.FrontLensMagnifications.Any(item => !double.IsFinite(item.Value) || item.Value <= 0))
                return "Увеличение фронтальной линзы должно быть положительным.";
            if (Settings.FrontLensMagnifications.Select(item => item.Value).Distinct().Count() != Settings.FrontLensMagnifications.Count)
                return "Значения фронтальной линзы должны быть уникальны.";
            if (!Settings.FrontLensMagnifications.Any(item =>
                Math.Abs(item.Value - Settings.SelectedFrontLensMagnification) < 1e-9))
                return "Выберите фронтальную линзу, установленную на микроскопе.";
        }
        if (Settings.CMountMagnification is { } cMount &&
            (!double.IsFinite(cMount) || cMount < 0.30 || cMount > 2.50))
            return "Увеличение C-mount должно быть в диапазоне 0,30–2,50× или оставаться пустым.";
        return null;
    }
}

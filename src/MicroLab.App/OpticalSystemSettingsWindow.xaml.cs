using System.Globalization;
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

    private void AddStereoMagnification_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParsePositiveValue(StereoMagnificationInput, "увеличение зума", out double value)) return;
        if (value > 1000)
        {
            ShowInputError("Увеличение зума должно быть не больше 1000×.");
            return;
        }
        if (Settings.StereoMagnifications.Any(item => Math.Abs(item.Value - value) < 1e-9))
        {
            ShowInputError("Такое увеличение зума уже есть в списке.");
            return;
        }

        var option = new MagnificationOption(value);
        InsertSorted(Settings.StereoMagnifications, option);
        StereoMagnificationsGrid.SelectedItem = option;
        StereoMagnificationsGrid.ScrollIntoView(option);
        StereoMagnificationInput.Clear();
        StereoMagnificationInput.Focus();
    }

    private void RemoveStereoMagnification_Click(object sender, RoutedEventArgs e)
    {
        StereoMagnificationsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        StereoMagnificationsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (StereoMagnificationsGrid.SelectedItem is MagnificationOption option)
            Settings.StereoMagnifications.Remove(option);
    }

    private void AddFrontLens_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParsePositiveValue(FrontLensInput, "увеличение фронтальной линзы", out double value)) return;
        if (Settings.FrontLensMagnifications.Any(item => Math.Abs(item.Value - value) < 1e-9))
        {
            ShowInputError("Такое увеличение фронтальной линзы уже есть в списке.");
            return;
        }

        var option = new MagnificationOption(value);
        InsertSorted(Settings.FrontLensMagnifications, option);
        FrontLensMagnificationsGrid.SelectedItem = option;
        FrontLensMagnificationsGrid.ScrollIntoView(option);
        FrontLensInput.Clear();
        FrontLensInput.Focus();
    }

    private static void InsertSorted(System.Collections.ObjectModel.ObservableCollection<MagnificationOption> items,
        MagnificationOption option)
    {
        int index = 0;
        while (index < items.Count && items[index].Value < option.Value) index++;
        items.Insert(index, option);
    }

    private bool TryParsePositiveValue(TextBox input, string label, out double value)
    {
        string text = input.Text.Trim();
        bool parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        if (parsed && double.IsFinite(value) && value > 0) return true;
        ShowInputError($"Введите корректное положительное значение: {label}.");
        input.Focus();
        input.SelectAll();
        return false;
    }

    private void ShowInputError(string message) =>
        MessageBox.Show(this, message, "Некорректное значение", MessageBoxButton.OK, MessageBoxImage.Warning);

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
        {
            if (Settings.StereoMagnifications.Count == 0)
                return "Добавьте хотя бы одно значение увеличения зума.";
            if (Settings.StereoMagnifications.Any(item => !double.IsFinite(item.Value) || item.Value <= 0 ||
                item.Value > 1000))
                return "Значения увеличения зума должны быть положительными и не больше 1000×.";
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

using System.Globalization;
using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using MicroLab.Wpf;
using MicroLab.Calibration;
using MicroLab.Methods.Abstractions;
using Microsoft.Win32;

namespace MicroLab.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AccessControlStore _accessControl;
    private readonly IMethodCatalog _methodCatalog;

    public MainWindow(MainViewModel vm, AccessControlStore accessControl, IMethodCatalog methodCatalog)
    {
        InitializeComponent();
        _accessControl = accessControl;
        _methodCatalog = methodCatalog;
        DataContext = _vm = vm;
        Loaded += (_, _) => BeginSessionOnLogin();
        PreviewMouseDown += OnWindowPreviewMouseDown;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closing += (_, _) => _vm.Dispose();
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsInsideImageViewer(e.OriginalSource as DependencyObject))
            _vm.DeselectSelectedMeasurement();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is PasswordBox) return;
        if (_vm.DeleteSelectedMeasurement()) e.Handled = true;
    }

    private static bool IsInsideImageViewer(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ZoomImageView || source is CameraView) return true;
            if (source is Visual || source is Visual3D)
                source = VisualTreeHelper.GetParent(source);
            else if (source is FrameworkContentElement frameworkContent)
                source = frameworkContent.Parent;
            else if (source is ContentElement content)
                source = ContentOperations.GetParent(content);
            else
                source = LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void BeginSessionOnLogin()
    {
        string? existing = _vm.FindContinuableSessionFolder();
        if (!string.IsNullOrWhiteSpace(existing))
        {
            var dialog = new SessionContinueWindow(existing) { Owner = this };
            if (dialog.ShowDialog() == false)
            {
                RunFileAction(() => _vm.EnsureAutomaticSession());
                return;
            }
            RunFileAction(() => _vm.ContinueSession(existing));
            if (_vm.IsSessionActive) return;
        }
        RunFileAction(() => _vm.EnsureAutomaticSession());
    }

    private void NewSession_Click(object sender, RoutedEventArgs e)
    {
        RunFileAction(() => _vm.EnsureAutomaticSession());
    }

    private void EndSession_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Завершить текущий сеанс? Все события уже записаны в его папку.",
                "Завершение сеанса", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            RunFileAction(_vm.EndSession);
    }

    private void SessionEventLog_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SessionEvents.Count == 0) return;
        var title = _vm.SessionDisplayText;
        new SessionEventLogWindow(title, _vm.SessionEvents) { Owner = this }.ShowDialog();
    }

    private void MethodMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: IMicroscopeMethod method })
            _vm.StartMethodCommand.Execute(method);
    }

    private void SwitchUser_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsSessionActive && MessageBox.Show(this,
                "Смена пользователя завершит текущий сеанс и запишет его журнал. Продолжить?",
                "Смена пользователя", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        ((App)Application.Current).SwitchUser(this);
    }

    private void RegisterCamera_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            MessageBox.Show(this, _vm.RegisterConnectedCamera(), "Регистрация камеры",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Регистрация камеры",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AccessControl_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsAdmin) return;
        var dialog = new UserManagementWindow(_accessControl, _methodCatalog.Methods) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.SelectedEnvironmentAccount is { } account)
        {
            if (_vm.IsSessionActive)
            {
                MessageBox.Show(this, "Перед редактированием окружения завершите текущий сеанс.",
                    "Права доступа", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            RunFileAction(() => _vm.SwitchEnvironmentTo(account));
        }
    }

    private void ReturnToMyEnvironment_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsAdmin) return;
        RunFileAction(_vm.ReturnToMyEnvironment);
    }

    private void CameraSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new CameraSettingsWindow(_vm, _vm.CreateCameraSettingsDraft()) { Owner = this };
        if (dialog.ShowDialog() == true)
            RunFileAction(() => _vm.ApplyCameraSettings(dialog.Settings));
        else
        {
            _vm.RestoreCameraOrientation();
            _vm.RestoreCameraExposure();
        }
    }

    private void OpticalSystemSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpticalSystemSettingsWindow(_vm, _vm.CreateOpticalSystemSettingsDraft()) { Owner = this };
        if (dialog.ShowDialog() == true)
            RunFileAction(() => _vm.ApplyOpticalSystemSettings(dialog.Settings));
    }

    private void FilesSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FilesSettingsWindow(_vm.CreateFilesSettingsDraft()) { Owner = this };
        if (dialog.ShowDialog() == true)
            RunFileAction(() => _vm.ApplyFilesSettings(dialog.Settings));
    }

    private void EdfSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.CanOpenEdfSettings) return;
        var dialog = new EdfSettingsWindow(_vm.CreateEdfSettingsDraft()) { Owner = this };
        if (dialog.ShowDialog() == true)
            RunFileAction(() => _vm.ApplyEdfSettings(dialog.Settings));
    }

    private void DiagnosticsSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsAdmin) return;
        new DiagnosticsSettingsWindow(_vm) { Owner = this }.ShowDialog();
    }

    private void MeasurementSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new MeasurementSettingsWindow(_vm.CreateMeasurementSettingsDraft()) { Owner = this };
        if (dialog.ShowDialog() == true)
            RunFileAction(() => _vm.ApplyMeasurementSettings(dialog.Settings));
    }

    private void OpenImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            InitialDirectory = ExistingDirectory(_vm.DefaultSaveDirectory),
            Title = "Открыть изображение",
            Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|Все файлы|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dlg.ShowDialog(this) != true) return;
        RunFileAction(() => _vm.OpenImage(dlg.FileName));
    }

    private void OpenVideo_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            InitialDirectory = ExistingDirectory(_vm.DefaultSaveDirectory),
            Title = "Открыть видео",
            Filter = "Видеофайлы|*.mp4;*.avi;*.mov;*.mkv;*.wmv;*.m4v;*.webm|Все файлы|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;
        RunFileAction(() =>
        {
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        });
    }

    private void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            InitialDirectory = ExistingDirectory(_vm.DefaultSaveDirectory),
            Title = "Открыть отчёт Markdown",
            Filter = "Отчёты Markdown|*.md;*.markdown|Все файлы|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;
        RunFileAction(() => _vm.OpenMarkdownReport(dialog.FileName));
    }

    private void Save_Click(object sender, RoutedEventArgs e) =>
        RunFileAction(() => _vm.SaveSelected());

    private void GenerateMeasurementReport_Click(object sender, RoutedEventArgs e) =>
        RunFileAction(() => _vm.GenerateMeasurementReport(_accessControl.GetReportHeader()));

    private void ExportReportDocx_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedWorkspaceTab is not MarkdownReportTab report) return;
        var dialog = new SaveFileDialog
        {
            Title = "Экспорт отчёта в DOCX",
            FileName = Path.GetFileNameWithoutExtension(report.Path) + ".docx",
            DefaultExt = ".docx",
            Filter = "Документ Word (*.docx)|*.docx",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            MarkdownDocxExporter.Export(report.Markdown, dialog.FileName, report.Path);
            MessageBox.Show(this, "Отчёт экспортирован в DOCX:\n" + dialog.FileName,
                "Экспорт отчёта", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось экспортировать отчёт в DOCX: " + ex.Message,
                "Экспорт отчёта", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PrintReport_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedWorkspaceTab is not MarkdownReportTab report) return;
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        FlowDocument document = report.Document;
        document.PageWidth = dialog.PrintableAreaWidth;
        document.PageHeight = dialog.PrintableAreaHeight;
        document.ColumnWidth = dialog.PrintableAreaWidth;
        document.PagePadding = new Thickness(40);
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, report.Header);
    }

    private void ExportMeasurementResults_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.MeasurementResultRows.Count == 0)
        {
            MessageBox.Show(this, "На выбранной вкладке пока нет измерений.", "Экспорт результатов",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string baseName = _vm.SelectedWorkspaceTab is SnapshotTab snapshot
            ? Path.GetFileNameWithoutExtension(snapshot.Path)
            : "measurements";
        var dialog = new SaveFileDialog
        {
            InitialDirectory = ExistingDirectory(_vm.DefaultSaveDirectory),
            Title = "Сохранить результаты измерений",
            Filter = "CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = baseName + "_measurements.csv",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) == true)
            RunFileAction(() => _vm.SaveMeasurementResultsCsv(dialog.FileName));
    }

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        string fileName = _vm.SelectedWorkspaceTab is SnapshotTab snapshot
            ? Path.GetFileNameWithoutExtension(snapshot.Path)
            : $"{_vm.SnapshotPrefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}";
        var dlg = new SaveImageWindow(_vm.DefaultSaveDirectory, fileName, _vm.SnapshotFormatFilterIndex)
        {
            Owner = this,
        };
        if (dlg.ShowDialog() != true) return;
        RunFileAction(() => _vm.SaveSelected(dlg.TargetPath, dlg.OverlayGraphics));
    }

    private static string ExistingDirectory(string path) =>
        Directory.Exists(path) ? path : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void SelectCalibrationReference_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<CalibrationRecord> candidates = _vm.GetCalibrationReferenceCandidates();
        if (candidates.Count == 0)
        {
            MessageBox.Show(this,
                "Не найдены опорные калибровки этой камеры с совместимым соотношением сторон.",
                "Опорная калибровка", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new CalibrationReferenceWindow(candidates) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedKey is not { } referenceKey) return;
        try
        {
            if (!_vm.ApplyCalibrationReference(referenceKey))
                MessageBox.Show(this,
                    "Выбранную опорную калибровку нельзя применить к этому снимку. Проверьте камеру, C-mount и геометрию кадра.",
                    "Опорная калибровка", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Не удалось применить опорную калибровку",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Calibration_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsAdmin) return;
        var dialog = new CalibrationWindow(_vm.GetCalibrationImage(), _vm.GetCalibrationRecords(),
            _vm.GetCalibrationCameraId(), _vm.CurrentObjectiveMagnification,
            _vm.GetCalibrationSupportedResolutions(), _vm.PreviewMagnifications,
            _vm.FrontLensMagnifications, _vm.CurrentFrontLensMagnification,
            _vm.CurrentCMountMagnification) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _vm.SetCalibrationMarks(dialog.CalibrationMarks);
            RunFileAction(() =>
            {
                _vm.SaveCalibrationRecords(dialog.CalibrationRecords);
                _vm.CurrentObjectiveMagnification = dialog.SelectedObjectiveMagnification;
                _vm.CurrentFrontLensMagnification = dialog.SelectedFrontLensMagnification;
            });
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        string version = typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "не указана";
        MessageBox.Show(this,
            $"MicroLab — захват видео с микроскопической камеры.\nВерсия: {version}",
            "О программе", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void RunFileAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Ошибка работы с файлом", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

public sealed class InvertBool : IValueConverter
{
    public static readonly InvertBool Instance = new();
    public object Convert(object value, Type t, object p, CultureInfo c) => value is not true;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is not true;
}

public sealed class NotNullToVisibility : IValueConverter
{
    public static readonly NotNullToVisibility Instance = new();
    public object Convert(object? value, Type t, object p, CultureInfo c) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

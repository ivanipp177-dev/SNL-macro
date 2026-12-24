using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MicroLab.Calibration;
using MicroLab.Core;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;

namespace MicroLab.App;

public partial class CalibrationWindow : Window
{
    private readonly BitmapSource? _currentImage;
    private readonly List<CalibrationRecordModel> _records;
    private readonly string? _cameraId;
    private readonly double[] _objectiveMagnifications;
    private readonly Resolution[] _supportedResolutions;
    private readonly double[] _frontLensMagnifications;
    private readonly double? _cMountMagnification;
    private readonly Dictionary<DataGridColumn, Resolution> _resolutionColumns = [];
    private readonly ObservableCollection<CalibrationTableRow> _rows = [];
    private DataGridColumn? _selectedResolutionColumn;
    private bool _hasUnsavedCalibrationChanges;

    public CalibrationWindow(BitmapSource? currentImage, IEnumerable<CalibrationRecordModel> existingRecords,
        string? cameraId, double selectedObjectiveMagnification,
        IEnumerable<Resolution> supportedResolutions, IEnumerable<double>? stereoMagnifications = null,
        IEnumerable<double>? frontLensMagnifications = null, double selectedFrontLensMagnification = 1.0,
        double? cMountMagnification = null)
    {
        InitializeComponent();
        _cMountMagnification = cMountMagnification;
        _frontLensMagnifications = (frontLensMagnifications ?? [selectedFrontLensMagnification])
            .Where(value => double.IsFinite(value) && value > 0).Distinct().Order().ToArray();
        if (_frontLensMagnifications.Length == 0) _frontLensMagnifications = [1.0];
        _currentImage = currentImage;
        _records = existingRecords.ToList();
        _cameraId = string.IsNullOrWhiteSpace(cameraId) ? null : cameraId.Trim();
        _objectiveMagnifications = (stereoMagnifications ?? [selectedObjectiveMagnification])
            .Where(magnification => magnification > 0)
            .Distinct()
            .Order()
            .ToArray();
        if (_objectiveMagnifications.Length == 0)
            _objectiveMagnifications = [selectedObjectiveMagnification > 0 ? selectedObjectiveMagnification : 4];
        _supportedResolutions = supportedResolutions
            .Where(resolution => resolution.Width > 0 && resolution.Height > 0)
            .GroupBy(resolution => (resolution.Width, resolution.Height))
            .Select(group => group.First())
            .OrderBy(resolution => (long)resolution.Width * resolution.Height)
            .ThenBy(resolution => resolution.Width)
            .ToArray();

        ObjectiveComboBox.ItemsSource = _objectiveMagnifications;
        ObjectiveComboBox.SelectedItem = _objectiveMagnifications.Contains(selectedObjectiveMagnification)
            ? selectedObjectiveMagnification
            : _objectiveMagnifications[0];
        FrontLensComboBox.ItemsSource = _frontLensMagnifications;
        FrontLensComboBox.SelectedItem = _frontLensMagnifications
            .FirstOrDefault(value => Math.Abs(value - selectedFrontLensMagnification) < 1e-9);
        if (FrontLensComboBox.SelectedItem is null) FrontLensComboBox.SelectedItem = _frontLensMagnifications[0];
        AllObjectivesRadio.IsChecked = true;
        CalibrationGrid.ItemsSource = _rows;

        if (_currentImage is null)
        {
            CurrentImageRadio.IsEnabled = false;
            FileSourceRadio.IsChecked = true;
        }
        if (_supportedResolutions.Length == 0)
        {
            CalibrateButtonEnabled(false);
            CalibrationResultText.Text = "Сначала выберите камеру с доступными разрешениями.";
        }
        RefreshTable();
    }

    public IReadOnlyList<CalibrationRecordModel> CalibrationRecords => _records;
    public IReadOnlyList<CalibrationMark> CalibrationMarks { get; private set; } = Array.Empty<CalibrationMark>();
    public double SelectedObjectiveMagnification =>
        ObjectiveComboBox.SelectedItem is double value ? value : _objectiveMagnifications[0];
    public double SelectedFrontLensMagnification =>
        FrontLensComboBox.SelectedItem is double value ? value : _frontLensMagnifications[0];

    private void BrowseImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выбрать изображение линейки с делениями 1 мм",
            Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|Все файлы|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true)
        {
            ImagePathBox.Text = dialog.FileName;
            FileSourceRadio.IsChecked = true;
        }
    }

    private void Calibrate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            BitmapSource image = GetInputImage();
            string cameraId = _cameraId ??
                throw new InvalidOperationException("Выберите камеру или используйте снимок с зарегистрированным S/N камеры.");
            byte[] grayscale = ToGrayscalePixels(image);
            var result = MicroLab.Calibration.MicrometerCalibrationAnalyzer.Analyze(grayscale, image.PixelWidth,
                image.PixelHeight, 1000.0);
            CalibrationMarks = result.Marks;
            double selectedObjective = SelectedObjectiveMagnification;
            double selectedFrontLens = SelectedFrontLensMagnification;
            double[] magnifications = AllObjectivesRadio.IsChecked == true
                ? _objectiveMagnifications
                : [selectedObjective];

            foreach (double magnification in magnifications)
            {
                // Экстраполяция по отношению зумов сохраняет выбранную фронтальную линзу.
                double scaleFactor = (double)selectedObjective / magnification;
                var key = new CalibrationKey(cameraId, magnification, image.PixelWidth, image.PixelHeight,
                    selectedFrontLens, _cMountMagnification);
                double scale = result.MicrometersPerPixel * scaleFactor;
                bool isMeasuredAtSelectedZoom = Math.Abs(magnification - selectedObjective) < 1e-9;
                var source = isMeasuredAtSelectedZoom
                    ? CalibrationSource.Measured
                    : CalibrationSource.CalculatedFromReference;
                CalibrationKey? referenceKey = isMeasuredAtSelectedZoom
                    ? null
                    : new CalibrationKey(cameraId, selectedObjective, image.PixelWidth, image.PixelHeight,
                        selectedFrontLens, _cMountMagnification);
                var record = new CalibrationRecordModel(key, scale, scale, DateTimeOffset.Now,
                    source, referenceKey);
                int existingIndex = _records.FindIndex(item => item.Key == key);
                if (existingIndex >= 0) _records[existingIndex] = record;
                else _records.Add(record);
            }

            MarkCalibrationChanges();
            RefreshTable();
            CalibrationResultText.Text =
                $"Распознано отметок: {result.DetectedMarks}; крайние отметки разделены {result.MinimumIntervals} минимальными интервалами. " +
                $"Проекция между ними: {result.DistanceBetweenExtremeMarksPixels:0.0} px; шаг: {result.MarkPitchPixels:0.0} px; " +
                $"наклон шкалы к горизонтали: {result.ScaleAngleDegrees:+0.00;-0.00;0.00}°. " +
                $"Размер пикселя для {selectedObjective}×: {result.MicrometersPerPixel.ToString("0.######", CultureInfo.CurrentCulture)} мкм/px" +
                 $" (фронтальная линза {selectedFrontLens:0.##}×; деление 1 мм).";
            if (magnifications.Length > 1)
                CalibrationResultText.Text += " Остальные увеличения зума пересчитаны обратно пропорционально зуму.";
        }
        catch (Exception ex)
        {
            if (!_hasUnsavedCalibrationChanges)
            {
                SaveButton.IsEnabled = false;
                CalibrationResultText.Text = "Калибровка не выполнена; изменений нет, сохранение отключено.";
            }
            MessageBox.Show(this, ex.Message, "Не удалось выполнить калибровку",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private BitmapSource GetInputImage()
    {
        if (CurrentImageRadio.IsChecked == true && _currentImage is not null)
            return _currentImage;
        string path = ImagePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidOperationException("Выберите файл изображения микрометра.");
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(Path.GetFullPath(path));
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static byte[] ToGrayscalePixels(BitmapSource source)
    {
        var gray = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0);
        gray.Freeze();
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        var pixels = new byte[checked(width * height)];
        gray.CopyPixels(pixels, width, 0);
        return pixels;
    }

    private void RefreshTable()
    {
        _selectedResolutionColumn = null;
        _rows.Clear();
        CalibrationGrid.Columns.Clear();
        _resolutionColumns.Clear();
        CalibrationGrid.Columns.Add(new DataGridTextColumn
        {
            Header = "Увеличение зума",
            Binding = new System.Windows.Data.Binding(nameof(CalibrationTableRow.Objective)),
            Width = new DataGridLength(1.2, DataGridLengthUnitType.Star),
            IsReadOnly = true,
        });

        foreach (Resolution resolution in _supportedResolutions)
        {
            string lookupKey = ResolutionLookupKey(resolution.Width, resolution.Height);
            var column = new DataGridTextColumn
            {
                Header = $"{resolution.Width}х{resolution.Height}",
                Binding = new System.Windows.Data.Binding($"PixelSizes[{lookupKey}]")
                {
                    Mode = System.Windows.Data.BindingMode.OneWay,
                    TargetNullValue = "—",
                },
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                IsReadOnly = true,
            };
            CalibrationGrid.Columns.Add(column);
            _resolutionColumns[column] = resolution;
        }

        foreach (double magnification in _objectiveMagnifications)
        {
            var values = new Dictionary<string, string>();
            var objectiveRecords = _records
                .Where(item => item.Key.CameraId == _cameraId &&
                    item.Key.CMountMagnification == _cMountMagnification && item.Key.ObjectiveMagnification > 0)
                .ToArray();
            foreach (Resolution resolution in _supportedResolutions)
            {
                var record = objectiveRecords
                    .Where(item => item.Key.Width == resolution.Width && item.Key.Height == resolution.Height)
                    .OrderBy(item => Math.Abs(item.Key.ObjectiveMagnification - magnification) +
                        Math.Abs(item.Key.FrontLensMagnification - SelectedFrontLensMagnification))
                    .ThenBy(item => item.Source == CalibrationSource.Measured ? 0 : 1)
                    .ThenByDescending(item => item.CalibratedAt)
                    .FirstOrDefault();
                bool isApproximation = record?.Source == CalibrationSource.CalculatedFromReference;
                double scaleFactorX = 1.0;
                double scaleFactorY = 1.0;
                if (record is not null)
                {
                    double opticalFactor = ((double)record.Key.ObjectiveMagnification / magnification) *
                        (record.Key.FrontLensMagnification / SelectedFrontLensMagnification);
                    scaleFactorX = opticalFactor * record.Key.Width / (double)resolution.Width;
                    scaleFactorY = opticalFactor * record.Key.Height / (double)resolution.Height;
                    isApproximation |= record.Key.Width != resolution.Width || record.Key.Height != resolution.Height ||
                        (record.Key.ObjectiveMagnification != magnification ||
                         Math.Abs(record.Key.FrontLensMagnification - SelectedFrontLensMagnification) >= 1e-9);
                }
                double scaleX = record is null ? 0 : record.MicrometersPerPixelX * scaleFactorX;
                double scaleY = record is null ? 0 : record.MicrometersPerPixelY * scaleFactorY;
                string value = record is null
                    ? "—"
                    : (Math.Abs(scaleX - scaleY) <= Math.Max(scaleX, scaleY) * 1e-9
                        ? scaleX.ToString("0.######", CultureInfo.CurrentCulture)
                        : $"X {scaleX:0.######} / Y {scaleY:0.######}");
                values[ResolutionLookupKey(resolution.Width, resolution.Height)] =
                    isApproximation ? $"≈ {value}" : value;
            }
            _rows.Add(new CalibrationTableRow(magnification, values));
        }
    }

    private void FrontLensComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) RefreshTable();
    }

    private static string ResolutionLookupKey(int width, int height) => $"{width}x{height}";

    private void DeleteRow_Click(object sender, RoutedEventArgs e) => DeleteSelectedRow();

    private void DeleteColumn_Click(object sender, RoutedEventArgs e) => DeleteSelectedColumn();

    private void CalibrationGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not DataGridColumnHeader)
            source = VisualTreeHelper.GetParent(source);
        if (source is not DataGridColumnHeader header || !_resolutionColumns.ContainsKey(header.Column))
        {
            if (_selectedResolutionColumn is not null)
            {
                var previousHeader = FindColumnHeader(_selectedResolutionColumn);
                if (previousHeader is not null) previousHeader.ClearValue(Control.BackgroundProperty);
            }
            _selectedResolutionColumn = null;
            return;
        }

        if (_selectedResolutionColumn is not null)
        {
            var previousHeader = FindColumnHeader(_selectedResolutionColumn);
            if (previousHeader is not null) previousHeader.ClearValue(Control.BackgroundProperty);
        }
        _selectedResolutionColumn = header.Column;
        header.Background = new SolidColorBrush(Color.FromRgb(220, 235, 250));
        CalibrationGrid.Focus();
        e.Handled = true;
    }

    private DataGridColumnHeader? FindColumnHeader(DataGridColumn column)
    {
        foreach (var header in FindVisualChildren<DataGridColumnHeader>(CalibrationGrid))
            if (ReferenceEquals(header.Column, column)) return header;
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T descendant in FindVisualChildren<T>(child)) yield return descendant;
        }
    }

    private void CalibrationGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete) return;
        if (_selectedResolutionColumn is not null)
            DeleteSelectedColumn();
        else if (Keyboard.FocusedElement is DataGridCell cell && _resolutionColumns.ContainsKey(cell.Column))
            DeleteSelectedColumn();
        else if (Keyboard.FocusedElement is DataGridRowHeader || CalibrationGrid.SelectedItem is CalibrationTableRow)
            DeleteSelectedRow();
        else if (CalibrationGrid.CurrentCell.Column is { } currentColumn && _resolutionColumns.ContainsKey(currentColumn))
            DeleteSelectedColumn();
        else
            return;
        e.Handled = true;
    }

    private void DeleteSelectedRow()
    {
        if (CalibrationGrid.SelectedItem is not CalibrationTableRow row) return;
        string itemName = "увеличения зума";
        if (MessageBox.Show(this, $"Удалить калибровки для {itemName} {row.Magnification}×?",
            "Удаление строки", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        int removed = _records.RemoveAll(record => record.Key.CameraId == _cameraId &&
            record.Key.ObjectiveMagnification == row.Magnification &&
            record.Key.CMountMagnification == _cMountMagnification &&
            Math.Abs(record.Key.FrontLensMagnification - SelectedFrontLensMagnification) < 1e-9);
        if (removed > 0) MarkCalibrationChanges();
        CalibrationResultText.Text = $"Удалены калибровки {itemName} {row.Magnification}×.";
        RefreshTable();
    }

    private void DeleteSelectedColumn()
    {
        DataGridColumn? column = _selectedResolutionColumn ?? CalibrationGrid.CurrentCell.Column;
        if (column is null || !_resolutionColumns.TryGetValue(column, out Resolution resolution))
        {
            column = CalibrationGrid.SelectedCells
                .Select(cell => cell.Column)
                .LastOrDefault(candidate => _resolutionColumns.ContainsKey(candidate));
            if (column is null || !_resolutionColumns.TryGetValue(column, out resolution)) return;
        }

        if (MessageBox.Show(this,
            $"Удалить калибровки для разрешения {resolution.Width} × {resolution.Height} во всех строках?",
            "Удаление столбца", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        int removed = _records.RemoveAll(record => record.Key.CameraId == _cameraId &&
            record.Key.Width == resolution.Width && record.Key.Height == resolution.Height &&
            record.Key.CMountMagnification == _cMountMagnification &&
            Math.Abs(record.Key.FrontLensMagnification - SelectedFrontLensMagnification) < 1e-9);
        if (removed > 0) MarkCalibrationChanges();
        CalibrationResultText.Text = $"Удалены калибровки для {resolution.Width} × {resolution.Height}.";
        RefreshTable();
    }

    private void MarkCalibrationChanges()
    {
        _hasUnsavedCalibrationChanges = true;
        SaveButton.IsEnabled = true;
    }

    private void CalibrateButtonEnabled(bool enabled) => CalibrateButton.IsEnabled = enabled;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasUnsavedCalibrationChanges) return;
        DialogResult = true;
    }
}

public sealed class CalibrationTableRow(double magnification, Dictionary<string, string> pixelSizes)
{
    public double Magnification { get; } = magnification;
    public string Objective => $"{Magnification}×";
    public Dictionary<string, string> PixelSizes { get; } = pixelSizes;
}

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
    private readonly int[] _objectiveMagnifications;
    private readonly Resolution[] _supportedResolutions;
    private readonly bool _isStereo;
    private readonly double[] _frontLensMagnifications;
    private readonly Dictionary<DataGridColumn, Resolution> _resolutionColumns = [];
    private readonly ObservableCollection<CalibrationTableRow> _rows = [];
    private DataGridColumn? _selectedResolutionColumn;

    public CalibrationWindow(BitmapSource? currentImage, IEnumerable<CalibrationRecordModel> existingRecords,
        string? cameraId, int selectedObjectiveMagnification, IEnumerable<ObjectiveProfile> objectives,
        IEnumerable<Resolution> supportedResolutions,
        bool isStereo = false, IEnumerable<int>? stereoMagnifications = null,
        IEnumerable<double>? frontLensMagnifications = null, double selectedFrontLensMagnification = 1.0)
    {
        InitializeComponent();
        _isStereo = isStereo;
        _frontLensMagnifications = (frontLensMagnifications ?? [selectedFrontLensMagnification])
            .Where(value => double.IsFinite(value) && value > 0).Distinct().Order().ToArray();
        if (_frontLensMagnifications.Length == 0) _frontLensMagnifications = [1.0];
        _currentImage = currentImage;
        _records = existingRecords.ToList();
        _cameraId = string.IsNullOrWhiteSpace(cameraId) ? null : cameraId.Trim();
        _objectiveMagnifications = (isStereo
                ? (stereoMagnifications ?? [selectedObjectiveMagnification])
                : objectives.Select(objective => objective.Magnification))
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
        if (_isStereo)
        {
            TargetMagnificationLabel.Text = "Увеличение зума для калибровочного снимка";
            CurrentImageRadio.Content = "Текущее изображение линейки с делениями 1 мм";
            SelectedObjectiveRadio.Content = "Только для этого увеличения зума";
            FrontLensPanel.Visibility = Visibility.Visible;
            FrontLensComboBox.ItemsSource = _frontLensMagnifications;
            FrontLensComboBox.SelectedItem = _frontLensMagnifications
                .FirstOrDefault(value => Math.Abs(value - selectedFrontLensMagnification) < 1e-9);
            if (FrontLensComboBox.SelectedItem is null) FrontLensComboBox.SelectedItem = _frontLensMagnifications[0];
            AllObjectivesRadio.Content = "Экстраполировать на все увеличения зума";
            AllObjectivesRadio.ToolTip = "Масштаб пересчитывается обратно пропорционально кратности зума; фронтальная линза включена в расчёт.";
            AllObjectivesRadio.IsChecked = true;
        }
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
    public int SelectedObjectiveMagnification =>
        ObjectiveComboBox.SelectedItem is int value ? value : _objectiveMagnifications[0];
    public double SelectedFrontLensMagnification =>
        FrontLensComboBox.SelectedItem is double value ? value : _frontLensMagnifications[0];

    private void BrowseImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = _isStereo ? "Выбрать изображение линейки с делениями 1 мм" : "Выбрать изображение микрометра",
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
                throw new InvalidOperationException("Выберите камеру или калибруйте снимок, содержащий ID камеры.");
            byte[] grayscale = ToGrayscalePixels(image);
            var result = MicroLab.Calibration.MicrometerCalibrationAnalyzer.Analyze(grayscale, image.PixelWidth,
                image.PixelHeight, _isStereo ? 1000.0 : 10.0);
            int selectedObjective = SelectedObjectiveMagnification;
            double selectedFrontLens = SelectedFrontLensMagnification;
            int[] magnifications = AllObjectivesRadio.IsChecked == true
                ? _objectiveMagnifications
                : [selectedObjective];

            foreach (int magnification in magnifications)
            {
                // Экстраполяция по отношению зумов сохраняет выбранную фронтальную линзу.
                double scaleFactor = (double)selectedObjective / magnification;
                var key = new CalibrationKey(cameraId, magnification, image.PixelWidth, image.PixelHeight,
                    _isStereo ? CalibrationMicroscopeMode.Stereo : CalibrationMicroscopeMode.Revolver,
                    _isStereo ? selectedFrontLens : 1.0);
                double scale = result.MicrometersPerPixel * scaleFactor;
                var record = new CalibrationRecordModel(key, scale, scale, DateTimeOffset.Now);
                int existingIndex = _records.FindIndex(item => item.Key == key);
                if (existingIndex >= 0) _records[existingIndex] = record;
                else _records.Add(record);
            }

            RefreshTable();
            CalibrationResultText.Text =
                $"Распознано отметок: {result.DetectedMarks}; крайние отметки разделены {result.MinimumIntervals} минимальными интервалами. " +
                $"Проекция между ними: {result.DistanceBetweenExtremeMarksPixels:0.0} px; шаг: {result.MarkPitchPixels:0.0} px; " +
                $"наклон шкалы к горизонтали: {result.ScaleAngleDegrees:+0.00;-0.00;0.00}°. " +
                $"Размер пикселя для {selectedObjective}×: {result.MicrometersPerPixel.ToString("0.######", CultureInfo.CurrentCulture)} мкм/px" +
                (_isStereo ? $" (фронтальная линза {selectedFrontLens:0.##}×; деление 1 мм)." : ".");
            if (magnifications.Length > 1)
                CalibrationResultText.Text += _isStereo
                    ? " Остальные увеличения зума пересчитаны обратно пропорционально зуму."
                    : " Значения для остальных объективов рассчитаны пропорционально кратности.";
        }
        catch (Exception ex)
        {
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
            Header = _isStereo ? "Увеличение зума" : "Объектив",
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

        foreach (int magnification in _objectiveMagnifications)
        {
            var values = new Dictionary<string, string>();
            var objectiveRecords = _records
                .Where(item => item.Key.CameraId == _cameraId &&
                    item.Key.MicroscopeMode == (_isStereo ? CalibrationMicroscopeMode.Stereo : CalibrationMicroscopeMode.Revolver) &&
                    (_isStereo || item.Key.ObjectiveMagnification == magnification))
                .ToArray();
            foreach (Resolution resolution in _supportedResolutions)
            {
                var record = objectiveRecords
                    .Where(item => item.Key.Width == resolution.Width && item.Key.Height == resolution.Height)
                    .OrderBy(item => Math.Abs(item.Key.ObjectiveMagnification - magnification) +
                        (_isStereo ? Math.Abs(item.Key.FrontLensMagnification - SelectedFrontLensMagnification) : 0))
                    .ThenByDescending(item => item.CalibratedAt)
                    .FirstOrDefault();
                bool isApproximation = false;
                if (record is null)
                {
                    record = objectiveRecords
                        .OrderBy(item => Math.Abs(item.Key.ObjectiveMagnification - magnification) +
                            (_isStereo ? Math.Abs(item.Key.FrontLensMagnification - SelectedFrontLensMagnification) : 0))
                        .ThenByDescending(item => item.CalibratedAt)
                        .FirstOrDefault();
                    isApproximation = record is not null;
                }

                double scaleFactorX = 1.0;
                double scaleFactorY = 1.0;
                if (record is not null)
                {
                    double opticalFactor = _isStereo
                        ? ((double)record.Key.ObjectiveMagnification / magnification) *
                          (record.Key.FrontLensMagnification / SelectedFrontLensMagnification)
                        : 1.0;
                    scaleFactorX = opticalFactor * record.Key.Width / (double)resolution.Width;
                    scaleFactorY = opticalFactor * record.Key.Height / (double)resolution.Height;
                    isApproximation |= record.Key.Width != resolution.Width || record.Key.Height != resolution.Height ||
                        (_isStereo && (record.Key.ObjectiveMagnification != magnification ||
                         Math.Abs(record.Key.FrontLensMagnification - SelectedFrontLensMagnification) >= 1e-9));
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
        if (IsInitialized && _isStereo) RefreshTable();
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
        string itemName = _isStereo ? "увеличения зума" : "объектива";
        if (MessageBox.Show(this, $"Удалить калибровки для {itemName} {row.Magnification}×?",
            "Удаление строки", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _records.RemoveAll(record => record.Key.CameraId == _cameraId &&
            record.Key.ObjectiveMagnification == row.Magnification &&
            record.Key.MicroscopeMode == (_isStereo ? CalibrationMicroscopeMode.Stereo : CalibrationMicroscopeMode.Revolver) &&
            (!_isStereo || Math.Abs(record.Key.FrontLensMagnification - SelectedFrontLensMagnification) < 1e-9));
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
        _records.RemoveAll(record => record.Key.CameraId == _cameraId &&
            record.Key.Width == resolution.Width && record.Key.Height == resolution.Height &&
            record.Key.MicroscopeMode == (_isStereo ? CalibrationMicroscopeMode.Stereo : CalibrationMicroscopeMode.Revolver) &&
            (!_isStereo || Math.Abs(record.Key.FrontLensMagnification - SelectedFrontLensMagnification) < 1e-9));
        CalibrationResultText.Text = $"Удалены калибровки для {resolution.Width} × {resolution.Height}.";
        RefreshTable();
    }

    private void CalibrateButtonEnabled(bool enabled) => CalibrateButton.IsEnabled = enabled;

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

public sealed class CalibrationTableRow(int magnification, Dictionary<string, string> pixelSizes)
{
    public int Magnification { get; } = magnification;
    public string Objective => $"{Magnification}×";
    public Dictionary<string, string> PixelSizes { get; } = pixelSizes;
}

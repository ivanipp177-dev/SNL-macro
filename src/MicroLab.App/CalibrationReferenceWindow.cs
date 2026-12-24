using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using MicroLab.Calibration;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;

namespace MicroLab.App;

internal sealed class CalibrationReferenceWindow : Window
{
    private readonly DataGrid _grid;

    public CalibrationKey? SelectedKey => (_grid.SelectedItem as CalibrationRecordModel)?.Key;

    public CalibrationReferenceWindow(IEnumerable<CalibrationRecordModel> records)
    {
        Title = "Выбрать опорную калибровку";
        Width = 900;
        Height = 480;
        MinWidth = 720;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            ItemsSource = records.ToArray(),
            Margin = new Thickness(10),
        };
        AddColumn("Зум", "Key.ObjectiveMagnification", "0.##×", 85);
        AddColumn("Фронтальная линза", "Key.FrontLensMagnification", "0.##×", 125);
        AddColumn("C-mount", "Key.CMountMagnification", "0.##×", 95);
        AddColumn("Разрешение", "", null, 130, record => $"{record.Key.Width}×{record.Key.Height}");
        AddColumn("Мкм/px X", "MicrometersPerPixelX", "0.######", 100);
        AddColumn("Мкм/px Y", "MicrometersPerPixelY", "0.######", 100);
        AddColumn("Источник", "Source", null, 130);
        _grid.MouseDoubleClick += (_, _) => Accept();

        var accept = new Button { Content = "Выбрать", IsDefault = true, MinWidth = 110, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(6) };
        accept.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Отмена", IsCancel = true, MinWidth = 90, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(6) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(6, 0, 10, 8),
        };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        var layout = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(_grid);
        Content = layout;
    }

    private void AddColumn(string header, string path, string? format, double width,
        Func<CalibrationRecordModel, string>? formatter = null)
    {
        DataGridColumn column = formatter is null
            ? new DataGridTextColumn
            {
                Header = header,
                Width = width,
                Binding = new Binding(path) { StringFormat = format is null ? null : "{0:" + format + "}" },
            }
            : new DataGridTextColumn
            {
                Header = header,
                Width = width,
                Binding = new Binding { Converter = new RecordDisplayConverter(formatter) },
            };
        _grid.Columns.Add(column);
    }

    private void Accept()
    {
        if (SelectedKey is null) return;
        DialogResult = true;
    }

    private sealed class RecordDisplayConverter(Func<CalibrationRecordModel, string> formatter) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            value is CalibrationRecordModel record ? formatter(record) : string.Empty;
        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            Binding.DoNothing;
    }
}

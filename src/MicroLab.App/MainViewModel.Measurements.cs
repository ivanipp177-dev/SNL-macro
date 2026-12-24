using System.IO;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicroLab.Capture;
using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Recording;
using MicroLab.Wpf;
using Microsoft.Extensions.Logging;

using MicroLab.Measurement;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;

namespace MicroLab.App;

public sealed partial class MainViewModel
{
    partial void OnSelectedWorkspaceTabChanged(WorkspaceTab? value)
    {
        UpdateCurrentTabResolutionInfo();
        if (value is MethodInstructionTab)
        {
            IsLineMeasurementMode = false;
            IsCircleMeasurementMode = false;
            IsEllipseMeasurementMode = false;
            IsFreeContourMeasurementMode = false;
            IsRectangleMeasurementMode = false;
            IsPolylineMeasurementMode = false;
        }
        if (_resultsTab is not null)
            _resultsTab.Measurements.CollectionChanged -= OnMeasurementResultsCollectionChanged;
        _resultsTab = value;
        if (_resultsTab is not null)
            _resultsTab.Measurements.CollectionChanged += OnMeasurementResultsCollectionChanged;
        RefreshMeasurementResultRows();
        OnPropertyChanged(nameof(SampleDescription));
        OnPropertyChanged(nameof(Conclusion));
        OnPropertyChanged(nameof(CanGenerateMeasurementReport));

        if (_trackedViewportTab is not null)
            _trackedViewportTab.PropertyChanged -= OnTrackedViewportTabPropertyChanged;
        _trackedViewportTab = value;
        if (_trackedViewportTab is not null)
            _trackedViewportTab.PropertyChanged += OnTrackedViewportTabPropertyChanged;

        OnPropertyChanged(nameof(IsSnapshotSelected));
        OnPropertyChanged(nameof(CanSelectCalibrationReference));
        OnPropertyChanged(nameof(SelectedImageInfo));
        OnPropertyChanged(nameof(MiniPreviewSource));
        OnPropertyChanged(nameof(MiniViewportRect));
        OnPropertyChanged(nameof(ScaleBarLengthMicrometers));
        NotifyCalibrationState();
        RefreshSelectedSnapshotColorAdjustment();
    }

    private void OnMeasurementResultsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RefreshMeasurementResultRows();

    partial void OnDuplicateLinearDimensionsInPixelsChanged(bool value)
    {
        _preferences.DuplicateLinearDimensionsInPixels = value;
        _preferences.Save();
        RefreshMeasurementResultRows();
    }

    private void RefreshMeasurementResultRows()
    {
        MeasurementResultRows.Clear();
        if (SelectedWorkspaceTab is not { } tab)
        {
            OnPropertyChanged(nameof(HasMeasurementResults));
            OnPropertyChanged(nameof(CanGenerateMeasurementReport));
            return;
        }

        var indices = new Dictionary<Type, int>();
        foreach (IMeasurementFigure figure in tab.Measurements)
        {
            if (figure is PolylineMeasurement { IsDisplacementCurve: true }) continue;
            int index = indices.TryGetValue(figure.GetType(), out int previous) ? previous + 1 : 1;
            indices[figure.GetType()] = index;
            MeasurementResultRow? row = figure switch
            {
                LineMeasurement line => new($"Линия {index}",
                    FormatLineMeasurement(line),
                    $"Наклон: {FormatAngle(GetLineAngleRadians(line))}°"),
                CircleMeasurement circle => new($"Окружность {index}",
                    $"R = {FormatLength(circle.RadiusMicrometers)}",
                    $"Площадь: {FormatArea(Math.PI * circle.RadiusMicrometers * circle.RadiusMicrometers)}\n" +
                    $"Периметр: {FormatLength(2 * Math.PI * circle.RadiusMicrometers)}"),
                EllipseMeasurement ellipse => new($"Эллипс {index}",
                    $"{FormatLength(2 * ellipse.SemiAxis1Micrometers)} × {FormatLength(2 * ellipse.SemiAxis2Micrometers)}",
                    $"Угол: {FormatAngle(ellipse.AngleRadians)}°\n" +
                    $"Площадь: {FormatArea(Math.PI * ellipse.SemiAxis1Micrometers * ellipse.SemiAxis2Micrometers)}\n" +
                    $"Периметр: {FormatLength(EllipsePerimeter(ellipse.SemiAxis1Micrometers, ellipse.SemiAxis2Micrometers))}"),
                FreeContourMeasurement contour => new($"Контур {index}",
                    $"Площадь: {FormatArea(contour.AreaMicrometersSquared)}",
                    $"Периметр: {FormatContourPerimeter(contour)}"),
                RectangleMeasurement rectangle => new($"Прямоугольник {index}",
                    $"{FormatLength(rectangle.WidthMicrometers)} × {FormatLength(rectangle.HeightMicrometers)}",
                    $"Наклон: {FormatAngle(rectangle.AngleRadians)}°\n" +
                    $"Площадь: {FormatArea(rectangle.WidthMicrometers * rectangle.HeightMicrometers)}\n" +
                    $"Периметр: {FormatLength(2 * (rectangle.WidthMicrometers + rectangle.HeightMicrometers))}"),
                PolylineMeasurement polyline => new($"Ломаная {index}",
                    FormatLength(polyline.LengthMicrometers), ""),
                _ => null,
            };
            if (row is not null) MeasurementResultRows.Add(row);
        }
        OnPropertyChanged(nameof(HasMeasurementResults));
        OnPropertyChanged(nameof(CanGenerateMeasurementReport));
    }

    private double GetLineAngleRadians(LineMeasurement line)
    {
        double dx = line.EndX - line.StartX;
        double dy = line.EndY - line.StartY;
        if (GetMeasurementImageSize() is { } size)
        {
            dx *= size.Width;
            dy *= size.Height;
        }
        return Math.Atan2(dy, dx);
    }

    private string FormatLineMeasurement(LineMeasurement line)
    {
        string micrometers = FormatLength(line.DistanceMicrometers);
        if (!DuplicateLinearDimensionsInPixels || GetMeasurementImageSize() is not { } size) return micrometers;
        double dx = (line.EndX - line.StartX) * size.Width;
        double dy = (line.EndY - line.StartY) * size.Height;
        double pixels = Math.Sqrt(dx * dx + dy * dy);
        return $"{micrometers} ({pixels.ToString("0.##", CultureInfo.CurrentCulture)} px)";
    }

    private string FormatContourPerimeter(FreeContourMeasurement contour)
    {
        if (contour.Vertices.Length < 3 || GetMeasurementImageSize() is not { } size ||
            !double.IsFinite(CurrentMicrometersPerPixel) || CurrentMicrometersPerPixel <= 0)
            return "—";
        double perimeterPixels = 0;
        for (int i = 0; i < contour.Vertices.Length; i++)
        {
            var a = contour.Vertices[i];
            var b = contour.Vertices[(i + 1) % contour.Vertices.Length];
            double dx = (b.X - a.X) * size.Width;
            double dy = (b.Y - a.Y) * size.Height;
            perimeterPixels += Math.Sqrt(dx * dx + dy * dy);
        }
        return FormatLength(perimeterPixels * CurrentMicrometersPerPixel);
    }

    private static double EllipsePerimeter(double semiAxis1, double semiAxis2)
    {
        double sum = semiAxis1 + semiAxis2;
        if (!double.IsFinite(semiAxis1) || !double.IsFinite(semiAxis2) || semiAxis1 <= 0 || semiAxis2 <= 0 || sum <= 0)
            return 0;
        double difference = semiAxis1 - semiAxis2;
        double h = difference * difference / (sum * sum);
        return Math.PI * sum * (1 + 3 * h / (10 + Math.Sqrt(4 - 3 * h)));
    }

    private string FormatLength(double value) => MeasurementUnitFormatter.Length(value,
        _preferences.MeasurementSignificantDigits);
    private string FormatArea(double value) => MeasurementUnitFormatter.Area(value,
        _preferences.MeasurementSignificantDigits);
    private string FormatAngle(double radians)
    {
        double degrees = radians * 180 / Math.PI % 180;
        if (degrees < 0) degrees += 180;
        return FormatMeasurementValue(degrees);
    }

    private string FormatMeasurementValue(double value)
    {
        if (!double.IsFinite(value) || value <= 0) return "0";
        int digits = Math.Clamp(_preferences.MeasurementSignificantDigits, 2, 4);
        int exponent = (int)Math.Floor(Math.Log10(value));
        int decimalPlaces = digits - 1 - exponent;
        if (decimalPlaces < 0)
        {
            double unit = Math.Pow(10, -decimalPlaces);
            return (Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit)
                .ToString("0", CultureInfo.CurrentCulture);
        }
        decimalPlaces = Math.Clamp(decimalPlaces, 0, 15);
        double rounded = Math.Round(value, decimalPlaces, MidpointRounding.AwayFromZero);
        if (rounded >= Math.Pow(10, exponent + 1))
        {
            exponent++;
            decimalPlaces = digits - 1 - exponent;
            if (decimalPlaces < 0)
            {
                double unit = Math.Pow(10, -decimalPlaces);
                return (Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit)
                    .ToString("0", CultureInfo.CurrentCulture);
            }
            decimalPlaces = Math.Clamp(decimalPlaces, 0, 15);
            rounded = Math.Round(value, decimalPlaces, MidpointRounding.AwayFromZero);
        }
        string format = decimalPlaces == 0 ? "0" : "0." + new string('0', decimalPlaces);
        return rounded.ToString(format, CultureInfo.CurrentCulture);
    }

    public void SaveMeasurementResultsCsv(string path)
    {
        if (MeasurementResultRows.Count == 0)
            throw new InvalidOperationException("Нет измерений для экспорта.");
        var csv = new StringBuilder("Фигура;Значение;Дополнительно\r\n");
        foreach (MeasurementResultRow row in MeasurementResultRows)
            csv.Append(CsvField(row.Figure)).Append(';')
                .Append(CsvField(row.Values)).Append(';')
                .Append(CsvField(row.Details)).Append("\r\n");
        File.WriteAllText(Path.GetFullPath(path), csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public void GenerateMeasurementReport(ReportHeaderSettings? reportHeader = null)
    {
        if (SelectedWorkspaceTab is not SnapshotTab snapshot)
            throw new InvalidOperationException("Выберите снимок, для которого нужно сформировать отчёт.");
        string imageName = Path.GetFileName(snapshot.Path);
        string directory = Path.GetDirectoryName(Path.GetFullPath(snapshot.Path))!;
        string stem = Path.GetFileNameWithoutExtension(snapshot.Path);
        string reportPath = Path.Combine(directory, stem + ".md");
        for (int suffix = 2; File.Exists(reportPath); suffix++)
            reportPath = Path.Combine(directory, $"{stem}_{suffix}.md");

        string reportStem = Path.GetFileNameWithoutExtension(reportPath);
        string illustratedStem = GetMeasurementOverlayFileStem(reportStem);
        string illustratedImagePath = Path.Combine(directory, illustratedStem + "_wm.png");
        for (int suffix = 2; File.Exists(illustratedImagePath); suffix++)
            illustratedImagePath = Path.Combine(directory, $"{illustratedStem}_wm_{suffix}.png");
        double overlayScale = double.IsFinite(snapshot.ZoomFactor) && snapshot.ZoomFactor > 0
            ? Math.Clamp(1.0 / snapshot.ZoomFactor, 0.25, 20.0)
            : 1.0;
        SaveBitmap(ComposeOverlay(snapshot.Image, snapshot, annotationScale: overlayScale), illustratedImagePath);
        string illustratedImageName = Path.GetFileName(illustratedImagePath);

        DateTimeOffset reportDate = DateTimeOffset.Now;
        DateTimeOffset? cameraCapturedAt = snapshot.Metadata?.Camera?.CapturedAt;
        bool hasCaptureTimestamp = cameraCapturedAt is { } captured && captured != default;
        DateTimeOffset captureDate = hasCaptureTimestamp
            ? cameraCapturedAt!.Value
            : new DateTimeOffset(File.GetCreationTime(snapshot.Path));

        reportHeader ??= ReportHeaderSettings.Empty;
        var markdown = new StringBuilder();
        AppendHeaderLine(markdown, "Организация", reportHeader.Organization);
        AppendHeaderLine(markdown, "Лаборатория", reportHeader.Laboratory);
        AppendHeaderLine(markdown, "Контакты", reportHeader.Contacts);
        if (markdown.Length > 0) markdown.AppendLine();
        markdown.AppendLine($"## Отчёт измерений — {MarkdownCell(stem)}");
        markdown.AppendLine();
        markdown.AppendLine($"**Описание образца:** {MarkdownCell(SampleDescription).Replace("\n", "<br>", StringComparison.Ordinal)}");
        markdown.AppendLine();
        markdown.AppendLine($"**Оператор:** {MarkdownCell(_identity.FullName)}");
        markdown.AppendLine();
        if (!string.IsNullOrWhiteSpace(_preferences.MicroscopeModel))
        {
            markdown.AppendLine($"**Модель микроскопа:** {MarkdownCell(_preferences.MicroscopeModel)}");
            markdown.AppendLine();
        }
        markdown.AppendLine($"- **Изображение:** [{MarkdownCell(imageName)}]({Uri.EscapeDataString(imageName)})");
        markdown.AppendLine($"- **Дата съёмки:** {captureDate.ToLocalTime():yyyy-MM-dd HH:mm:ss}{(hasCaptureTimestamp ? string.Empty : " (по дате создания файла)")}");
        markdown.AppendLine($"- **Дата отчёта:** {reportDate:yyyy-MM-dd HH:mm:ss}");
        markdown.AppendLine();
        markdown.AppendLine($"![Снимок с линиями измерений]({Uri.EscapeDataString(illustratedImageName)})");
        markdown.AppendLine();
        markdown.AppendLine("| Фигура | Результат | Дополнительные сведения |");
        markdown.AppendLine("|---|---|---|");
        foreach (MeasurementResultRow row in MeasurementResultRows)
        {
            string details = MarkdownCell(row.Details).Replace("\n", "<br>", StringComparison.Ordinal);
            markdown.AppendLine($"| {MarkdownCell(row.Figure)} | {MarkdownCell(row.Values)} | {details} |");
        }
        markdown.AppendLine();
        markdown.AppendLine("### Заключение");
        markdown.AppendLine();
        if (!string.IsNullOrWhiteSpace(Conclusion))
            markdown.AppendLine(MarkdownCell(Conclusion).Replace("\n", "<br>", StringComparison.Ordinal));

        string content = markdown.ToString();
        File.WriteAllText(reportPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        WorkspaceTabs.Add(new MarkdownReportTab(reportPath, content));
        SelectedWorkspaceTab = WorkspaceTabs[^1];
        Status = "Отчёт сформирован: " + Path.GetFileName(reportPath);
    }

    private static string GetMeasurementOverlayFileStem(string reportStem)
    {
        Match match = Regex.Match(reportStem, @"^EDF_Result_(20\d{6}_\d{6})_\d+(_\d+)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return reportStem;
        return "EDF_" + match.Groups[1].Value[2..] + match.Groups[2].Value;
    }

    private static void AppendHeaderLine(StringBuilder markdown, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        markdown.AppendLine($"**{label}:** {MarkdownCell(value.Trim())}");
    }

    private static string MarkdownCell(string? value) =>
        (value ?? string.Empty).Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);

    private static string CsvField(string value) =>
        "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private void OnTrackedViewportTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceTab.ViewportRect))
            OnPropertyChanged(nameof(MiniViewportRect));
        else if (e.PropertyName == nameof(SnapshotTab.DisplayImage))
            OnPropertyChanged(nameof(MiniPreviewSource));
    }

    public void DeselectSelectedMeasurement()
    {
        if (SelectedWorkspaceTab is not { } tab) return;
        tab.SelectedLineId = null;
        tab.SelectedCircleId = null;
        tab.SelectedEllipseId = null;
        tab.SelectedFreeContourId = null;
        tab.SelectedRectangleId = null;
        tab.SelectedPolylineId = null;
        tab.ScaleBarSelected = false;
    }

    [RelayCommand]
    private void ClearMeasurements()
    {
        CalibrationMarks.Clear();
        if (SelectedWorkspaceTab is not { } tab) return;
        IsLineMeasurementMode = false;
        IsCircleMeasurementMode = false;
        IsEllipseMeasurementMode = false;
        IsFreeContourMeasurementMode = false;
        IsRectangleMeasurementMode = false;
        IsPolylineMeasurementMode = false;
        tab.LineMeasurements.Clear();
        tab.CircleMeasurements.Clear();
        tab.EllipseMeasurements.Clear();
        tab.FreeContourMeasurements.Clear();
        tab.RectangleMeasurements.Clear();
        tab.PolylineMeasurements.Clear();
        tab.SelectedLineId = null;
        tab.SelectedCircleId = null;
        tab.SelectedEllipseId = null;
        tab.SelectedFreeContourId = null;
        tab.SelectedRectangleId = null;
        tab.SelectedPolylineId = null;
    }

    public bool DeleteSelectedMeasurement()
    {
        var tab = SelectedWorkspaceTab;
        if (tab is null) return false;

        if (tab.SelectedCircleId is { } circleId)
        {
            var circle = tab.CircleMeasurements.FirstOrDefault(item => item.Id == circleId);
            tab.SelectedCircleId = null;
            if (circle is null) return false;
            tab.CircleMeasurements.Remove(circle);
            return true;
        }

        if (tab.SelectedEllipseId is { } ellipseId)
        {
            var ellipse = tab.EllipseMeasurements.FirstOrDefault(item => item.Id == ellipseId);
            tab.SelectedEllipseId = null;
            if (ellipse is null) return false;
            tab.EllipseMeasurements.Remove(ellipse);
            return true;
        }

        if (tab.SelectedFreeContourId is { } contourId)
        {
            var contour = tab.FreeContourMeasurements.FirstOrDefault(item => item.Id == contourId);
            tab.SelectedFreeContourId = null;
            if (contour is null) return false;
            tab.FreeContourMeasurements.Remove(contour);
            return true;
        }

        if (tab.SelectedRectangleId is { } rectangleId)
        {
            var rectangle = tab.RectangleMeasurements.FirstOrDefault(item => item.Id == rectangleId);
            tab.SelectedRectangleId = null;
            if (rectangle is null) return false;
            tab.RectangleMeasurements.Remove(rectangle);
            return true;
        }

        if (tab.SelectedPolylineId is { } polylineId)
        {
            var polyline = tab.PolylineMeasurements.FirstOrDefault(item => item.Id == polylineId);
            tab.SelectedPolylineId = null;
            if (polyline is null) return false;
            tab.PolylineMeasurements.Remove(polyline);
            return true;
        }

        if (tab.SelectedLineId is not { } lineId) return false;
        var line = tab.LineMeasurements.FirstOrDefault(item => item.Id == lineId);
        tab.SelectedLineId = null;
        if (line is null) return false;
        tab.LineMeasurements.Remove(line);
        return true;
    }

    public MeasurementSettingsDraft CreateMeasurementSettingsDraft() => new(
        _preferences.MeasurementSignificantDigits,
        _preferences.MeasurementLineColorHex,
        _preferences.ScaleBarLengthMicrometers,
        _preferences.MeasurementResultFileFormat);

    public void ApplyMeasurementSettings(MeasurementSettingsDraft draft)
    {
        if (draft.SignificantDigits is < 2 or > 4)
            throw new InvalidOperationException("Число значащих цифр должно быть от 2 до 4.");
        if (!draft.TryGetScaleLength(out double scaleLength))
            throw new InvalidOperationException("Длина масштабной линейки должна быть от 0,01 до 1 000 000 мкм.");
        if (draft.SelectedLineColor is null || !Enum.IsDefined(draft.ResultFormat))
            throw new InvalidOperationException("Выберите цвет линий и формат результата.");

        _preferences.MeasurementSignificantDigits = draft.SignificantDigits;
        _preferences.MeasurementLineColorHex = draft.SelectedLineColor.Hex;
        _preferences.ScaleBarLengthMicrometers = scaleLength;
        _preferences.MeasurementResultFileFormat = draft.ResultFormat;
        _preferences.Save();
        OnPropertyChanged(nameof(MeasurementSignificantDigits));
        OnPropertyChanged(nameof(MeasurementLineColor));
        OnPropertyChanged(nameof(ScaleBarLengthMicrometers));
        RefreshMeasurementResultRows();
    }

    private static Color ParseColorHex(string hex)
    {
        string digits = hex.TrimStart('#');
        if (digits.Length == 6)
            return Color.FromRgb(
                Convert.ToByte(digits[..2], 16), Convert.ToByte(digits[2..4], 16), Convert.ToByte(digits[4..6], 16));
        if (digits.Length == 8)
            return Color.FromArgb(
                Convert.ToByte(digits[..2], 16), Convert.ToByte(digits[2..4], 16),
                Convert.ToByte(digits[4..6], 16), Convert.ToByte(digits[6..8], 16));
        return Colors.Yellow;
    }

}


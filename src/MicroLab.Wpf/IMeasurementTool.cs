using System.Windows;
using System.Windows.Media;
using MicroLab.Measurement;

namespace MicroLab.Wpf;

/// <summary>WPF-поведение отдельного инструмента измерения: визуализация и проверка попаданий.</summary>
public interface IMeasurementTool
{
    Type MeasurementType { get; }

    void Draw(DrawingContext drawingContext, IMeasurementFigure measurement,
        MeasurementToolContext context, bool selected);

    bool HitTest(IMeasurementFigure measurement, Point viewPoint, MeasurementToolContext context);

    /// <summary>Возвращает индекс маркера под указателем либо null, если маркер не найден.</summary>
    int? HitTestHandle(IMeasurementFigure measurement, Point viewPoint, MeasurementToolContext context);
}

/// <summary>Данные текущего преобразования и оформления, необходимые WPF-инструментам.</summary>
public sealed record MeasurementToolContext(
    double ImageWidth,
    double ImageHeight,
    double ViewScale,
    Func<Point, Point> ImageToView,
    Color LineColor,
    Size ViewSize,
    double PixelsPerDip,
    Func<double, string> FormatMeasurement,
    Action<DrawingContext, string, Point> DrawLabel,
    bool ShowPixelLength = true);

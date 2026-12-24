using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MicroLab.Measurement;
using DomainLineMeasurement = MicroLab.Measurement.LineMeasurement;

namespace MicroLab.Wpf;

/// <summary>Отрисовка, hit-test и состояние построения линейного измерения.</summary>
public sealed class LineMeasurementTool : IMeasurementTool
{
    private const int StartHandle = 0;
    private const int EndHandle = 1;
    private const int CenterHandle = 2;
    private const double HitTolerance = 8;
    private const double HandleHitRadius = 11;
    private Point _constructionStart;
    private Point _constructionEnd;
    private int? _dragHandleIndex;
    private Point _dragAnchorImage;
    private Point _dragOriginalStartImage;
    private Point _dragOriginalEndImage;

    public bool IsConstructing { get; private set; }
    public bool IsDraggingHandle => _dragHandleIndex is not null;
    public Guid? DraggedMeasurementId { get; private set; }

    public void BeginConstruction(Point imagePoint)
    {
        _constructionStart = _constructionEnd = imagePoint;
        IsConstructing = true;
    }

    public void UpdateConstruction(Point imagePoint) => _constructionEnd = imagePoint;

    public void ClearConstruction()
    {
        IsConstructing = false;
        _constructionStart = _constructionEnd = default;
    }

    public bool TryCompleteConstruction(Guid id, double imageWidth, double imageHeight,
        double micrometersPerPixel, out DomainLineMeasurement? measurement)
    {
        measurement = null;
        if (!IsConstructing) return false;
        IsConstructing = false;
        measurement = CreateMeasurement(id, _constructionStart, _constructionEnd,
            imageWidth, imageHeight, micrometersPerPixel);
        return measurement is not null;
    }

    public void DrawPending(DrawingContext drawingContext, MeasurementToolContext context,
        double micrometersPerPixel)
    {
        if (IsConstructing)
            DrawPreview(drawingContext, _constructionStart, _constructionEnd, context, micrometersPerPixel);
    }

    public Type MeasurementType => typeof(DomainLineMeasurement);

    /// <summary>Строит текущий предпросмотр отрезка во время создания.</summary>
    public void DrawPreview(DrawingContext drawingContext, Point startImage, Point endImage,
        MeasurementToolContext context, double micrometersPerPixel)
    {
        Point start = context.ImageToView(startImage);
        Point end = context.ImageToView(endImage);
        drawingContext.DrawLine(new Pen(new SolidColorBrush(context.LineColor), 2.2), start, end);
        double pixelLength = (endImage - startImage).Length;
        DrawLabel(drawingContext, FormatLengthLabel(pixelLength * micrometersPerPixel, pixelLength, context),
            start, end, context.ViewSize, context.PixelsPerDip);
    }

    /// <summary>Создаёт модель отрезка, если его длина не меньше одного пикселя.</summary>
    public DomainLineMeasurement? CreateMeasurement(Guid id, Point startImage, Point endImage,
        double imageWidth, double imageHeight, double micrometersPerPixel)
    {
        double pixelLength = (endImage - startImage).Length;
        if (pixelLength < 1 || imageWidth <= 0 || imageHeight <= 0) return null;
        return new DomainLineMeasurement(id,
            startImage.X / imageWidth, startImage.Y / imageHeight,
            endImage.X / imageWidth, endImage.Y / imageHeight,
            pixelLength * micrometersPerPixel);
    }

    public void BeginHandleDrag(Guid measurementId, DomainLineMeasurement line, int handleIndex,
        Point dragAnchorImage, double imageWidth, double imageHeight)
    {
        if (handleIndex is < StartHandle or > CenterHandle)
            throw new ArgumentOutOfRangeException(nameof(handleIndex));
        _dragHandleIndex = handleIndex;
        _dragAnchorImage = dragAnchorImage;
        _dragOriginalStartImage = new Point(line.StartX * imageWidth, line.StartY * imageHeight);
        _dragOriginalEndImage = new Point(line.EndX * imageWidth, line.EndY * imageHeight);
        DraggedMeasurementId = measurementId;
    }

    public void BeginHandleDrag(DomainLineMeasurement line, int handleIndex, Point dragAnchorImage,
        double imageWidth, double imageHeight) =>
        BeginHandleDrag(line.Id, line, handleIndex, dragAnchorImage, imageWidth, imageHeight);

    public DomainLineMeasurement UpdateHandleDrag(DomainLineMeasurement line, Point movingImage,
        double imageWidth, double imageHeight, double micrometersPerPixel)
    {
        if (_dragHandleIndex is not { } handleIndex) return line;
        Point start = _dragOriginalStartImage;
        Point end = _dragOriginalEndImage;
        if (handleIndex == StartHandle)
            start = movingImage;
        else if (handleIndex == EndHandle)
            end = movingImage;
        else
        {
            Vector delta = movingImage - _dragAnchorImage;
            delta.X = Math.Clamp(delta.X, -Math.Min(start.X, end.X), imageWidth - Math.Max(start.X, end.X));
            delta.Y = Math.Clamp(delta.Y, -Math.Min(start.Y, end.Y), imageHeight - Math.Max(start.Y, end.Y));
            start += delta;
            end += delta;
        }

        return line with
        {
            StartX = start.X / imageWidth,
            StartY = start.Y / imageHeight,
            EndX = end.X / imageWidth,
            EndY = end.Y / imageHeight,
            DistanceMicrometers = (end - start).Length * micrometersPerPixel,
        };
    }

    public void CancelHandleDrag()
    {
        _dragHandleIndex = null;
        _dragAnchorImage = default;
        _dragOriginalStartImage = default;
        _dragOriginalEndImage = default;
        DraggedMeasurementId = null;
    }

    /// <summary>Совместимый stateless API для вызывающего кода предыдущей версии.</summary>
    public DomainLineMeasurement UpdateDraggedMeasurement(DomainLineMeasurement line,
        int handleIndex, Point dragAnchorImage, Point originalStartImage, Point originalEndImage,
        Point movingImage, double imageWidth, double imageHeight, double micrometersPerPixel)
    {
        Point start = originalStartImage;
        Point end = originalEndImage;
        if (handleIndex == StartHandle)
            start = movingImage;
        else if (handleIndex == EndHandle)
            end = movingImage;
        else if (handleIndex == CenterHandle)
        {
            Vector delta = movingImage - dragAnchorImage;
            delta.X = Math.Clamp(delta.X, -Math.Min(start.X, end.X), imageWidth - Math.Max(start.X, end.X));
            delta.Y = Math.Clamp(delta.Y, -Math.Min(start.Y, end.Y), imageHeight - Math.Max(start.Y, end.Y));
            start += delta;
            end += delta;
        }
        else throw new ArgumentOutOfRangeException(nameof(handleIndex));

        return line with
        {
            StartX = start.X / imageWidth,
            StartY = start.Y / imageHeight,
            EndX = end.X / imageWidth,
            EndY = end.Y / imageHeight,
            DistanceMicrometers = (end - start).Length * micrometersPerPixel,
        };
    }

    public void Draw(DrawingContext drawingContext, IMeasurementFigure measurement,
        MeasurementToolContext context, bool selected)
    {
        if (measurement is not DomainLineMeasurement line)
            throw new ArgumentException("LineMeasurementTool принимает только отрезок.", nameof(measurement));

        Point startImage = new(line.StartX * context.ImageWidth, line.StartY * context.ImageHeight);
        Point endImage = new(line.EndX * context.ImageWidth, line.EndY * context.ImageHeight);
        Point start = context.ImageToView(startImage);
        Point end = context.ImageToView(endImage);
        double pixelLength = (endImage - startImage).Length;
        Color color = selected ? Color.FromRgb(64, 196, 255) : context.LineColor;
        drawingContext.DrawLine(new Pen(new SolidColorBrush(color), 2.2), start, end);
        DrawLabel(drawingContext, FormatLengthLabel(line.DistanceMicrometers, pixelLength, context),
            start, end, context.ViewSize, context.PixelsPerDip);
        if (selected) DrawHandles(drawingContext, start, end);
    }

    public bool HitTest(IMeasurementFigure measurement, Point viewPoint, MeasurementToolContext context)
    {
        if (measurement is not DomainLineMeasurement line) return false;
        GetScreenEndpoints(line, context, out Point start, out Point end);
        Vector segment = end - start;
        double lengthSquared = segment.LengthSquared;
        double t = lengthSquared <= 0 ? 0 : Math.Clamp(Vector.Multiply(viewPoint - start, segment) / lengthSquared, 0, 1);
        Point closest = start + t * segment;
        return (viewPoint - closest).Length <= HitTolerance;
    }

    public int? HitTestHandle(IMeasurementFigure measurement, Point viewPoint, MeasurementToolContext context)
    {
        if (measurement is not DomainLineMeasurement line) return null;
        GetScreenEndpoints(line, context, out Point start, out Point end);
        Point center = new((start.X + end.X) / 2, (start.Y + end.Y) / 2);
        if ((viewPoint - center).Length <= HandleHitRadius) return CenterHandle;
        if ((viewPoint - start).Length <= HandleHitRadius) return StartHandle;
        if ((viewPoint - end).Length <= HandleHitRadius) return EndHandle;
        return null;
    }

    private static string FormatLengthLabel(double micrometers, double pixels, MeasurementToolContext context) =>
        context.ShowPixelLength
            ? $"{context.FormatMeasurement(micrometers)} мкм · {pixels.ToString("0.0", CultureInfo.CurrentCulture)} px"
            : $"{context.FormatMeasurement(micrometers)} мкм";

    private static void GetScreenEndpoints(DomainLineMeasurement line, MeasurementToolContext context,
        out Point start, out Point end)
    {
        start = context.ImageToView(new Point(line.StartX * context.ImageWidth, line.StartY * context.ImageHeight));
        end = context.ImageToView(new Point(line.EndX * context.ImageWidth, line.EndY * context.ImageHeight));
    }

    private static void DrawHandles(DrawingContext context, Point start, Point end)
    {
        Point center = new((start.X + end.X) / 2, (start.Y + end.Y) / 2);
        var outline = new Pen(new SolidColorBrush(Color.FromRgb(25, 30, 35)), 1.5);
        context.DrawEllipse(Brushes.White, outline, start, 6.5, 6.5);
        context.DrawEllipse(Brushes.White, outline, end, 6.5, 6.5);
        context.DrawEllipse(new SolidColorBrush(Color.FromRgb(255, 145, 0)), outline, center, 5.5, 5.5);
    }

    private static void DrawLabel(DrawingContext context, string label, Point start, Point end,
        Size viewSize, double pixelsPerDip)
    {
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 13, Brushes.White, pixelsPerDip);
        Point middle = new((start.X + end.X) / 2, (start.Y + end.Y) / 2);
        double x = Math.Clamp(middle.X + 9, 2, Math.Max(2, viewSize.Width - text.Width - 14));
        double y = middle.Y - text.Height - 8;
        if (y < 2) y = Math.Min(viewSize.Height - text.Height - 8, middle.Y + 10);
        y = Math.Clamp(y, 2, Math.Max(2, viewSize.Height - text.Height - 8));
        var labelRect = new Rect(x, y, text.Width + 12, text.Height + 6);
        context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(220, 24, 28, 32)), null,
            labelRect, 4, 4);
        context.DrawText(text, new Point(x + 6, y + 3));
    }
}

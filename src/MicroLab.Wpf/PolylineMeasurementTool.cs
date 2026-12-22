using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MicroLab.Measurement;
using DomainPolylineMeasurement = MicroLab.Measurement.PolylineMeasurement;

namespace MicroLab.Wpf;

/// <summary>Отрисовка, hit-test, построение и пересчёт незамкнутой ломаной.</summary>
public sealed class PolylineMeasurementTool : IMeasurementTool
{
    private const double HitTolerance = 9;
    private const double NodeHitRadius = 11;
    private readonly List<Point> _pendingPoints = [];
    private string? _constructionError;
    private int _draggedNodeIndex = -1;
    private bool _isDraggingWholePolyline;
    private Point _wholeDragStart;
    private MeasurementPoint[]? _wholeDragVertices;

    public bool IsDraggingNode => _draggedNodeIndex >= 0 || _isDraggingWholePolyline;
    public Guid? DraggedMeasurementId { get; private set; }

    public void BeginNodeDrag(Guid measurementId, DomainPolylineMeasurement polyline, int nodeIndex)
    {
        if (nodeIndex < 0 || nodeIndex >= polyline.Vertices.Length)
            throw new ArgumentOutOfRangeException(nameof(nodeIndex));
        _draggedNodeIndex = nodeIndex;
        DraggedMeasurementId = measurementId;
    }

    /// <summary>Обратная совместимость с вызывающим кодом, передающим только модель и индекс узла.</summary>
    public void BeginNodeDrag(DomainPolylineMeasurement polyline, int nodeIndex) =>
        BeginNodeDrag(polyline.Id, polyline, nodeIndex);

    public void BeginPolylineDrag(Guid measurementId, DomainPolylineMeasurement polyline, Point anchorImage)
    {
        _draggedNodeIndex = -1;
        _isDraggingWholePolyline = true;
        DraggedMeasurementId = measurementId;
        _wholeDragStart = anchorImage;
        _wholeDragVertices = polyline.Vertices.ToArray();
    }

    public DomainPolylineMeasurement? UpdateNodeDrag(DomainPolylineMeasurement polyline,
        Point movingImage, double imageWidth, double imageHeight, double micrometersPerPixel)
    {
        if (_isDraggingWholePolyline && _wholeDragVertices is { } original && imageWidth > 0 && imageHeight > 0)
        {
            Vector delta = movingImage - _wholeDragStart;
            MeasurementPoint[] translated = original.Select(point => new MeasurementPoint(
                Math.Clamp(point.X + delta.X / imageWidth, 0, 1),
                Math.Clamp(point.Y + delta.Y / imageHeight, 0, 1))).ToArray();
            return polyline with { Vertices = translated };
        }
        return _draggedNodeIndex < 0 ? null : UpdateDraggedMeasurement(polyline, _draggedNodeIndex,
            movingImage, imageWidth, imageHeight, micrometersPerPixel);
    }

    public void CancelNodeDrag()
    {
        _draggedNodeIndex = -1;
        _isDraggingWholePolyline = false;
        _wholeDragVertices = null;
        DraggedMeasurementId = null;
    }

    public Type MeasurementType => typeof(DomainPolylineMeasurement);
    public int PendingPointCount => _pendingPoints.Count;
    public string? ConstructionError => _constructionError;

    public void ClearConstruction()
    {
        _pendingPoints.Clear();
        _constructionError = null;
    }

    public bool AddConstructionPoint(Point point)
    {
        _constructionError = null;
        if (_pendingPoints.Count > 0 && (point - _pendingPoints[^1]).Length < 1) return false;
        _pendingPoints.Add(point);
        return true;
    }

    public bool TryCompleteConstruction(Guid id, double imageWidth, double imageHeight,
        double micrometersPerPixel, out DomainPolylineMeasurement? measurement)
    {
        measurement = null;
        if (_pendingPoints.Count < 2)
        {
            _pendingPoints.Clear();
            _constructionError = "Для ломаной нужно не менее двух узлов.";
            return false;
        }
        Point[] points = _pendingPoints.ToArray();
        _pendingPoints.Clear();
        if (!TryCreateMeasurement(id, points, imageWidth, imageHeight,
            micrometersPerPixel, out measurement) || measurement is null)
        {
            _constructionError = "Длина ломаной должна быть больше нуля.";
            return false;
        }
        _constructionError = null;
        return true;
    }

    public void DrawPending(DrawingContext drawingContext, MeasurementToolContext context)
    {
        if (_pendingPoints.Count == 0) return;
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(64, 196, 255)), 2.2);
        Point[] viewPoints = _pendingPoints.Select(context.ImageToView).ToArray();
        for (int i = 1; i < viewPoints.Length; i++)
            drawingContext.DrawLine(pen, viewPoints[i - 1], viewPoints[i]);
        for (int i = 0; i < viewPoints.Length; i++)
            DrawConstructionPoint(drawingContext, viewPoints[i], i + 1, context.PixelsPerDip);
        context.DrawLabel(drawingContext,
            "ЛКМ — добавить узел; ПКМ — завершить ломаную", new Point(10, 130));
    }

    /// <summary>Создаёт измеренную ломаную, требующую не менее одного пикселя длины.</summary>
    public bool TryCreateMeasurement(Guid id, IReadOnlyList<Point> points, double imageWidth,
        double imageHeight, double micrometersPerPixel, out DomainPolylineMeasurement? measurement)
    {
        measurement = null;
        if (points.Count < 2 || imageWidth <= 0 || imageHeight <= 0) return false;
        double lengthPixels = CalculateLength(points);
        if (!double.IsFinite(lengthPixels) || lengthPixels < 1) return false;
        MeasurementPoint[] normalized = points.Select(point =>
            new MeasurementPoint(point.X / imageWidth, point.Y / imageHeight)).ToArray();
        measurement = new DomainPolylineMeasurement(id, normalized, lengthPixels * micrometersPerPixel);
        return true;
    }

    /// <summary>Заменяет узел и возвращает пересчитанную модель либо null при нулевой длине.</summary>
    public DomainPolylineMeasurement? UpdateDraggedMeasurement(DomainPolylineMeasurement polyline,
        int nodeIndex, Point movingImage, double imageWidth, double imageHeight,
        double micrometersPerPixel)
    {
        if (nodeIndex < 0 || nodeIndex >= polyline.Vertices.Length) return null;
        Point[] points = polyline.Vertices.Select(point =>
            new Point(point.X * imageWidth, point.Y * imageHeight)).ToArray();
        points[nodeIndex] = movingImage;
        double lengthPixels = CalculateLength(points);
        if (!double.IsFinite(lengthPixels) || lengthPixels <= 0) return null;
        MeasurementPoint[] normalized = points.Select(point =>
            new MeasurementPoint(point.X / imageWidth, point.Y / imageHeight)).ToArray();
        return polyline with
        {
            Vertices = normalized,
            LengthMicrometers = lengthPixels * micrometersPerPixel,
        };
    }

    private static double CalculateLength(IReadOnlyList<Point> points) =>
        MeasurementGeometry.PolylineLength(points.Select(point =>
            new MeasurementPoint(point.X, point.Y)).ToArray());

    public void Draw(DrawingContext drawingContext, IMeasurementFigure measurement,
        MeasurementToolContext context, bool selected)
    {
        if (measurement is not DomainPolylineMeasurement polyline)
            throw new ArgumentException("PolylineMeasurementTool принимает только ломаную.", nameof(measurement));
        Point[] points = GetViewPoints(polyline, context);
        if (polyline.Vertices.Length < 2)
        {
            if (selected) DrawNodes(drawingContext, points, context.PixelsPerDip);
            return;
        }

        Color color = selected ? Color.FromRgb(64, 196, 255) :
            polyline.IsDisplacementCurve ? Color.FromRgb(255, 220, 0) : context.LineColor;
        var pen = new Pen(new SolidColorBrush(color), 2.2);
        for (int i = 1; i < points.Length; i++)
            drawingContext.DrawLine(pen, points[i - 1], points[i]);
        if (!polyline.IsDisplacementCurve)
        {
            Point labelAnchor = new(points.Average(point => point.X) + 8,
                points.Average(point => point.Y) - 10);
            context.DrawLabel(drawingContext,
                $"L = {context.FormatMeasurement(polyline.LengthMicrometers)} мкм", labelAnchor);
        }

        if (selected) DrawNodes(drawingContext, points, context.PixelsPerDip);
    }

    public bool HitTest(IMeasurementFigure measurement, Point viewPoint, MeasurementToolContext context)
    {
        if (measurement is not DomainPolylineMeasurement polyline || polyline.Vertices.Length < 2)
            return false;
        Point[] points = GetViewPoints(polyline, context);
        for (int i = 1; i < points.Length; i++)
        {
            Point start = points[i - 1];
            Vector segment = points[i] - start;
            double lengthSquared = segment.LengthSquared;
            double t = lengthSquared <= 0 ? 0 : Math.Clamp(
                Vector.Multiply(viewPoint - start, segment) / lengthSquared, 0, 1);
            if ((viewPoint - (start + t * segment)).Length <= HitTolerance) return true;
        }
        return false;
    }

    public int? HitTestHandle(IMeasurementFigure measurement, Point viewPoint, MeasurementToolContext context)
    {
        if (measurement is not DomainPolylineMeasurement polyline) return null;
        Point[] points = GetViewPoints(polyline, context);
        for (int i = 0; i < points.Length; i++)
            if ((viewPoint - points[i]).Length <= NodeHitRadius) return i;
        return null;
    }

    private static Point[] GetViewPoints(DomainPolylineMeasurement polyline, MeasurementToolContext context) =>
        polyline.Vertices.Select(point => context.ImageToView(new Point(
            point.X * context.ImageWidth, point.Y * context.ImageHeight))).ToArray();

    private static void DrawConstructionPoint(DrawingContext context, Point point,
        int number, double pixelsPerDip)
    {
        var outline = new Pen(new SolidColorBrush(Color.FromRgb(25, 30, 35)), 1.5);
        context.DrawEllipse(new SolidColorBrush(Color.FromRgb(64, 196, 255)), outline, point, 6, 6);
        var text = new FormattedText(number.ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Brushes.Black, pixelsPerDip);
        context.DrawText(text, new Point(point.X + 8, point.Y - 8));
    }

    private static void DrawNodes(DrawingContext context, IReadOnlyList<Point> points, double pixelsPerDip)
    {
        var outline = new Pen(new SolidColorBrush(Color.FromRgb(25, 30, 35)), 1.5);
        for (int i = 0; i < points.Count; i++)
        {
            Point point = points[i];
            context.DrawEllipse(Brushes.White, outline, point, 6.5, 6.5);
            var number = new FormattedText((i + 1).ToString(CultureInfo.CurrentCulture),
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10,
                Brushes.White, pixelsPerDip);
            context.DrawText(number, new Point(point.X + 8, point.Y + 3));
        }
    }
}

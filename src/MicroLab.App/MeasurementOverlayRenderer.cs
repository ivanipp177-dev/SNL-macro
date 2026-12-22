using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MicroLab.Wpf;

using MicroLab.Measurement;
using DomainLineMeasurement = MicroLab.Measurement.LineMeasurement;
using DomainCircleMeasurement = MicroLab.Measurement.CircleMeasurement;
using DomainEllipseMeasurement = MicroLab.Measurement.EllipseMeasurement;
using DomainFreeContourMeasurement = MicroLab.Measurement.FreeContourMeasurement;
using DomainRectangleMeasurement = MicroLab.Measurement.RectangleMeasurement;
using DomainPolylineMeasurement = MicroLab.Measurement.PolylineMeasurement;
namespace MicroLab.App;

internal static class MeasurementOverlayRenderer
{
    public static BitmapSource Compose(BitmapSource image, WorkspaceTab tab, double micrometersPerPixel,
        Color lineColor, int significantDigits, double scaleBarLengthMicrometers, double labelFontSize = 13)
    {
        int width = image.PixelWidth;
        int height = image.PixelHeight;
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawImage(image, new Rect(0, 0, width, height));
            foreach (var line in tab.Measurements.OfType<DomainLineMeasurement>())
            {
                Point start = new(line.StartX * width, line.StartY * height);
                Point end = new(line.EndX * width, line.EndY * height);
                context.DrawLine(new Pen(new SolidColorBrush(lineColor), 2.2), start, end);
                Point middle = new((start.X + end.X) / 2 + 9, (start.Y + end.Y) / 2 - 10);
                DrawLabel(context, $"{Format(line.DistanceMicrometers, significantDigits)} мкм", middle, width, height, labelFontSize);
            }

            foreach (var circle in tab.Measurements.OfType<DomainCircleMeasurement>())
            {
                Point center = new(circle.CenterX * width, circle.CenterY * height);
                double radius = circle.RadiusFraction * width;
                context.DrawEllipse(null, new Pen(new SolidColorBrush(lineColor), 2.2), center, radius, radius);
                DrawLabel(context, $"R = {Format(circle.RadiusMicrometers, significantDigits)} мкм",
                    new Point(center.X + radius + 8, center.Y - 10), width, height, labelFontSize);
            }

            foreach (var ellipse in tab.Measurements.OfType<DomainEllipseMeasurement>())
            {
                Point center = new(ellipse.CenterX * width, ellipse.CenterY * height);
                double axis1 = ellipse.SemiAxis1Fraction * width;
                double axis2 = ellipse.SemiAxis2Fraction * width;
                context.PushTransform(RotationTransform(center, ellipse.AngleRadians));
                context.DrawEllipse(null, new Pen(new SolidColorBrush(lineColor), 2.2), new Point(0, 0), axis1, axis2);
                context.Pop();
                Point labelPoint = new(center.X + Math.Cos(ellipse.AngleRadians) * axis1 + 8,
                    center.Y + Math.Sin(ellipse.AngleRadians) * axis1 - 10);
                DrawLabel(context,
                    $"a = {Format(ellipse.SemiAxis1Micrometers, significantDigits)} мкм; b = {Format(ellipse.SemiAxis2Micrometers, significantDigits)} мкм",
                    labelPoint, width, height, labelFontSize);
            }

            foreach (var contour in tab.Measurements.OfType<DomainFreeContourMeasurement>())
            {
                if (contour.Vertices.Length < 3) continue;
                Point[] points = contour.Vertices.Select(point => new Point(point.X * width, point.Y * height)).ToArray();
                var geometry = new StreamGeometry();
                using (var geometryContext = geometry.Open())
                {
                    geometryContext.BeginFigure(points[0], isFilled: true, isClosed: true);
                    geometryContext.PolyLineTo(points.Skip(1).ToArray(), isStroked: true, isSmoothJoin: false);
                }
                geometry.Freeze();
                context.DrawGeometry(new SolidColorBrush(Color.FromArgb(24, lineColor.R, lineColor.G, lineColor.B)),
                    new Pen(new SolidColorBrush(lineColor), 2.2), geometry);
                Point anchor = new(points.Average(point => point.X) + 8, points.Average(point => point.Y) - 10);
                DrawLabel(context, $"S = {Format(contour.AreaMicrometersSquared, significantDigits)} мкм²", anchor, width, height, labelFontSize);
            }

            foreach (var rectangle in tab.Measurements.OfType<DomainRectangleMeasurement>())
            {
                Point center = new(rectangle.CenterX * width, rectangle.CenterY * height);
                double halfWidth = rectangle.HalfWidthFraction * width;
                double halfHeight = rectangle.HalfHeightFraction * width;
                context.PushTransform(RotationTransform(center, rectangle.AngleRadians));
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(22, lineColor.R, lineColor.G, lineColor.B)),
                    new Pen(new SolidColorBrush(lineColor), 2.2),
                    new Rect(-halfWidth, -halfHeight, halfWidth * 2, halfHeight * 2));
                context.Pop();
                Point anchor = new(center.X + Math.Cos(rectangle.AngleRadians) * halfWidth + 8,
                    center.Y + Math.Sin(rectangle.AngleRadians) * halfWidth - 10);
                DrawLabel(context,
                    $"{Format(rectangle.WidthMicrometers, significantDigits)} × {Format(rectangle.HeightMicrometers, significantDigits)} мкм",
                    anchor, width, height, labelFontSize);
            }

            foreach (var polyline in tab.Measurements.OfType<DomainPolylineMeasurement>())
            {
                if (polyline.Vertices.Length < 2) continue;
                Point[] points = polyline.Vertices.Select(point => new Point(point.X * width, point.Y * height)).ToArray();
                Color color = polyline.IsDisplacementCurve ? Color.FromRgb(255, 220, 0) : lineColor;
                var pen = new Pen(new SolidColorBrush(color), 2.2);
                for (int i = 1; i < points.Length; i++) context.DrawLine(pen, points[i - 1], points[i]);
                if (!polyline.IsDisplacementCurve)
                {
                    Point anchor = new(points.Average(point => point.X) + 8, points.Average(point => point.Y) - 10);
                    DrawLabel(context, $"L = {Format(polyline.LengthMicrometers, significantDigits)} мкм", anchor, width, height, labelFontSize);
                }
            }

            if (tab.ScaleBarVisible && double.IsFinite(micrometersPerPixel) && micrometersPerPixel > 0 &&
                double.IsFinite(scaleBarLengthMicrometers) && scaleBarLengthMicrometers > 0)
                DrawScaleBar(context, tab, width, height, micrometersPerPixel, scaleBarLengthMicrometers, significantDigits, labelFontSize);
        }

        var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        rendered.Freeze();
        return rendered;
    }

    private static MatrixTransform RotationTransform(Point center, double angle) => new(new Matrix(
        Math.Cos(angle), Math.Sin(angle), -Math.Sin(angle), Math.Cos(angle), center.X, center.Y));

    private static void DrawScaleBar(DrawingContext context, WorkspaceTab tab, int width, int height,
        double micrometersPerPixel, double preferredMicrometers, int significantDigits, double labelFontSize)
    {
        double micrometers = preferredMicrometers;
        double length = micrometers / micrometersPerPixel;
        double maxLength = Math.Max(1, width - 48);
        if (length > maxLength)
        {
            double maxMicrometers = maxLength * micrometersPerPixel;
            double unit = Math.Pow(10, Math.Floor(Math.Log10(maxMicrometers)));
            double scaled = maxMicrometers / unit;
            micrometers = (scaled >= 5 ? 5 : scaled >= 2 ? 2 : 1) * unit;
            length = micrometers / micrometersPerPixel;
        }
        if (!double.IsFinite(length) || length <= 0) return;

        Point start;
        if (tab.ScaleBarPosition is { } position)
        {
            double imageX = tab.ViewportRect.Left + position.X * tab.ViewportRect.Width;
            double imageY = tab.ViewportRect.Top + position.Y * tab.ViewportRect.Height;
            start = new Point(imageX * width, imageY * height);
        }
        else
        {
            start = new Point(width - length - 24, height - 26);
        }
        start = new Point(Math.Clamp(start.X, 8, Math.Max(8, width - length - 8)),
            Math.Clamp(start.Y, 18, Math.Max(18, height - 12)));
        Point end = new(start.X + length, start.Y);
        var shadow = new Pen(new SolidColorBrush(Color.FromArgb(220, 20, 24, 28)), 5);
        var line = new Pen(Brushes.White, 2.6);
        context.DrawLine(shadow, start, end);
        context.DrawLine(line, start, end);
        context.DrawLine(shadow, new Point(start.X, start.Y - 6), new Point(start.X, start.Y + 6));
        context.DrawLine(shadow, new Point(end.X, end.Y - 6), new Point(end.X, end.Y + 6));
        context.DrawLine(line, new Point(start.X, start.Y - 6), new Point(start.X, start.Y + 6));
        context.DrawLine(line, new Point(end.X, end.Y - 6), new Point(end.X, end.Y + 6));
        DrawLabel(context, $"{Format(micrometers, significantDigits)} мкм",
            new Point(start.X + length / 2 - 26, start.Y - 26), width, height, labelFontSize);
    }

    private static void DrawLabel(DrawingContext context, string value, Point location, int width, int height,
        double fontSize = 13)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), fontSize, Brushes.White, 1);
        double x = Math.Clamp(location.X, 2, Math.Max(2, width - text.Width - 14));
        double y = Math.Clamp(location.Y, 2, Math.Max(2, height - text.Height - 8));
        var rect = new Rect(x, y, text.Width + 12, text.Height + 6);
        context.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(220, 24, 28, 32)), null, rect, 4, 4);
        context.DrawText(text, new Point(x + 6, y + 3));
    }

    private static string Format(double value, int significantDigits)
    {
        if (!double.IsFinite(value) || value <= 0) return "0";
        int digits = Math.Clamp(significantDigits, 2, 4);
        int exponent = (int)Math.Floor(Math.Log10(value));
        int decimalPlaces = digits - 1 - exponent;
        if (decimalPlaces < 0)
        {
            double unit = Math.Pow(10, -decimalPlaces);
            double rounded = Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit;
            return rounded.ToString("0", CultureInfo.CurrentCulture);
        }
        decimalPlaces = Math.Clamp(decimalPlaces, 0, 15);
        double result = Math.Round(value, decimalPlaces, MidpointRounding.AwayFromZero);
        if (result >= Math.Pow(10, exponent + 1))
        {
            exponent++;
            decimalPlaces = digits - 1 - exponent;
            if (decimalPlaces < 0)
            {
                double unit = Math.Pow(10, -decimalPlaces);
                double rounded = Math.Round(value / unit, MidpointRounding.AwayFromZero) * unit;
                return rounded.ToString("0", CultureInfo.CurrentCulture);
            }
            decimalPlaces = Math.Clamp(decimalPlaces, 0, 15);
            result = Math.Round(value, decimalPlaces, MidpointRounding.AwayFromZero);
        }
        string format = decimalPlaces == 0 ? "0" : "0." + new string('0', decimalPlaces);
        return result.ToString(format, CultureInfo.CurrentCulture);
    }
}

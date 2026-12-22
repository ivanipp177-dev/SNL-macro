namespace MicroLab.Measurement;

/// <summary>Незамкнутая измеренная ломаная; вершины заданы в нормализованных координатах изображения.</summary>
public sealed record PolylineMeasurement(
    Guid Id,
    MeasurementPoint[] Vertices,
    double LengthMicrometers) : IMeasurementFigure
{
    public bool IsDisplacementCurve { get; init; }
}

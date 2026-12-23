namespace MicroLab.App;

/// <summary>Пользовательская запись объектива оптической системы.</summary>
public sealed class ObjectiveProfile
{
    public int Magnification { get; set; }
    public double? NumericalAperture { get; set; }
    public double? WorkingDistanceMm { get; set; }

    public ObjectiveProfile Clone() => new()
    {
        Magnification = Magnification,
        NumericalAperture = NumericalAperture,
        WorkingDistanceMm = WorkingDistanceMm,
    };

    public override string ToString() => $"{Magnification}×";

    public static List<ObjectiveProfile> CreateDefaults() =>
    [
        new() { Magnification = 4 },
        new() { Magnification = 10 },
        new() { Magnification = 20 },
        new() { Magnification = 40 },
        new() { Magnification = 100 },
    ];
}

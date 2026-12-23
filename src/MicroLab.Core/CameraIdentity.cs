namespace MicroLab.Core;

/// <summary>Идентификация физической камеры, независимая от USB-порта.</summary>
public interface ICameraIdentity
{
    string Model { get; }
    string SerialNumber { get; }
}

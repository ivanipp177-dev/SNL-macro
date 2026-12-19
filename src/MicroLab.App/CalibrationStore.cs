using System.IO;
using System.Text.Json;
using MicroLab.Calibration;

namespace MicroLab.App;

/// <summary>Общее для всех локальных ролей хранилище калибровок, управляемое Admin.</summary>
internal static class CalibrationStore
{
    private static readonly string StoragePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SNL-macro", "calibrations.json");

    public static IReadOnlyList<CalibrationRecord> Load()
    {
        if (!File.Exists(StoragePath)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<CalibrationRecord>>(File.ReadAllText(StoragePath)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    public static void Save(IEnumerable<CalibrationRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        string directory = Path.GetDirectoryName(StoragePath)!;
        Directory.CreateDirectory(directory);
        string temporaryPath = StoragePath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(records.ToList(),
            new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, StoragePath, overwrite: true);
    }
}

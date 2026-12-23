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
            List<CalibrationRecord>? records = JsonSerializer.Deserialize<List<CalibrationRecord>>(File.ReadAllText(StoragePath));
            if (records is null || records.Any(record => record is null || record.Key is null ||
                    !double.IsFinite(record.MicrometersPerPixelX) || record.MicrometersPerPixelX <= 0 ||
                    !double.IsFinite(record.MicrometersPerPixelY) || record.MicrometersPerPixelY <= 0))
                throw new JsonException("Calibration store contains an invalid record.");
            return records;
        }
        catch (JsonException)
        {
            if (File.Exists(StoragePath)) CorruptStorageBackup.Preserve(StoragePath);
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

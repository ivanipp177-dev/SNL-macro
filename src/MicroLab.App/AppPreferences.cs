using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Imaging;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;

namespace MicroLab.App;

public enum ImageFileFormat
{
    Png,
    Jpeg,
    Bmp,
    Tiff,
}

public enum MeasurementResultFormat
{
    Markdown,
    Text,
    Csv,
    Excel,
}

internal sealed class AppPreferences
{
    [JsonIgnore] private string? _storagePath;

    public AppPreferences() { }

    public string SessionDirectory { get; set; } = DefaultSessionDirectory;
    public string VideoDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "video");
    public bool VideoDirectoryIsCustom { get; set; }
    public string WorkingDirectory { get; set; } = DefaultWorkingDirectory;
    public string SnapshotPrefix { get; set; } = "snap";
    public string SessionPrefix { get; set; } = "S";
    public ImageFileFormat SnapshotFormat { get; set; } = ImageFileFormat.Png;
    public int CurrentObjectiveMagnification { get; set; } = 4;
    public List<ObjectiveProfile> Objectives { get; set; } = ObjectiveProfile.CreateDefaults();
    public MicroscopeDesignType MicroscopeType { get; set; } = MicroscopeDesignType.Revolver;
    public List<int> StereoMagnifications { get; set; } = [1, 2, 3, 4, 5, 6];
    public List<double> FrontLensMagnifications { get; set; } = [0.75, 1.0, 2.0];
    public double SelectedFrontLensMagnification { get; set; } = 1.0;
    public double? CMountMagnification { get; set; }
    public int MeasurementSignificantDigits { get; set; } = 2;
    public string MeasurementLineColorHex { get; set; } = "#FFFFFF00";
    public double ScaleBarLengthMicrometers { get; set; } = 10;
    public MeasurementResultFormat MeasurementResultFileFormat { get; set; } = MeasurementResultFormat.Markdown;
    public string? CameraProvider { get; set; }
    public string? CameraId { get; set; }
    public bool AutoExposureOnStartup { get; set; } = true;
    public double? StartupExposureMs { get; set; }
    public double? StartupGain { get; set; }
    public double StartupExposureMinMs { get; set; } = 0.1;
    public double StartupExposureMaxMs { get; set; } = 2000;
    public double StartupGainMin { get; set; } = 100;
    public double StartupGainMax { get; set; } = 500;
    public bool CameraRotate180 { get; set; }
    public bool CameraFlipHorizontal { get; set; }
    public bool CameraFlipVertical { get; set; }
    public bool ExcludeCoincidentEdfFrames { get; set; }
    public Resolution? EdfResolution { get; set; }
    public int EdfMaxFramesLow { get; set; } = EdfCaptureProfile.DefaultLowFrames;
    public int EdfMaxFramesHigh { get; set; } = EdfCaptureProfile.DefaultHighFrames;
    public int EdfIntervalLowMs { get; set; } = EdfCaptureProfile.DefaultLowIntervalMs;
    public int EdfIntervalHighMs { get; set; } = EdfCaptureProfile.DefaultHighIntervalMs;
    public bool EdfShowDebugInfo { get; set; }
    public bool EdfDeleteStackFramesOnNewSession { get; set; }
    public Resolution? VideoResolution { get; set; }
    public Resolution? PhotoResolution { get; set; }
    [JsonIgnore]
    public List<CalibrationRecordModel> Calibrations { get; set; } = [];

    // Raw JSON permits one-time migration from the pre-library record shape.
    [JsonPropertyName("Calibrations")]
    public List<JsonElement>? SerializedCalibrations { get; set; }

    private static string DefaultWorkingDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } path
            ? path
            : AppContext.BaseDirectory;

    private static string DefaultSessionDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) is { Length: > 0 } pictures
            ? pictures
            : DefaultWorkingDirectory,
        "SNL-macro", "Sessions");

    private static string LegacyPreferencesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SNL-macro", "settings.json");

    private static string ProfilePreferencesPath(string accountId)
    {
        string safeId = new string(accountId.Where(char.IsLetterOrDigit).ToArray());
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SNL-macro", "Profiles", safeId, "settings.json");
    }

    public static AppPreferences Load(string? accountId = null, bool importLegacySettings = false)
    {
        string profilePath = ProfilePreferencesPath(string.IsNullOrWhiteSpace(accountId) ? "default" : accountId);
        try
        {
            string sourcePath = profilePath;
            bool importedLegacy = false;
            if (!File.Exists(sourcePath) && importLegacySettings && File.Exists(LegacyPreferencesPath))
            {
                sourcePath = LegacyPreferencesPath;
                importedLegacy = true;
            }
            var serializerOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var preferences = File.Exists(sourcePath)
                ? JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(sourcePath), serializerOptions) ?? new AppPreferences()
                : new AppPreferences();
            preferences._storagePath = profilePath;
            bool migratedCalibrationRecords = false;
            var calibrationRecords = new List<CalibrationRecordModel>();
            foreach (JsonElement item in preferences.SerializedCalibrations ?? [])
            {
                try
                {
                    if (TryGetProperty(item, "Key", out _))
                    {
                        var current = item.Deserialize<CalibrationRecordModel>(serializerOptions);
                        if (current is not null) calibrationRecords.Add(current);
                    }
                    else
                    {
                        var legacy = item.Deserialize<LegacyCalibrationSettingsEntry>(serializerOptions);
                        if (legacy is null) continue;
                        calibrationRecords.Add(LegacyCalibrationSettingsMigration.Migrate(
                            new LegacyCalibrationEntry(legacy.ObjectiveMagnification, legacy.Width, legacy.Height,
                                legacy.MicrometersPerPixel, legacy.CalibratedAt), preferences.CameraId));
                        migratedCalibrationRecords = true;
                    }
                }
                catch
                {
                    // Skip malformed individual records while retaining the rest of the settings file.
                }
            }
            preferences.Calibrations = calibrationRecords;
            if (string.IsNullOrWhiteSpace(preferences.SessionDirectory))
                preferences.SessionDirectory = DefaultSessionDirectory;
            if (string.IsNullOrWhiteSpace(preferences.WorkingDirectory))
                preferences.WorkingDirectory = DefaultWorkingDirectory;
            if (string.IsNullOrWhiteSpace(preferences.VideoDirectory))
                preferences.VideoDirectory = Path.Combine(AppContext.BaseDirectory, "video");
            string defaultVideo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "video"));
            string currentVideo = Path.GetFullPath(preferences.VideoDirectory);
            if (!string.Equals(currentVideo, defaultVideo, StringComparison.OrdinalIgnoreCase))
                preferences.VideoDirectoryIsCustom = true;
            if (string.IsNullOrWhiteSpace(preferences.SnapshotPrefix) ||
                preferences.SnapshotPrefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                preferences.SnapshotPrefix = "snap";
            preferences.SessionPrefix = MicroLab.Session.SessionFolderName.Sanitize(preferences.SessionPrefix);
            if (!Enum.IsDefined(preferences.SnapshotFormat))
                preferences.SnapshotFormat = ImageFileFormat.Png;
            preferences.Objectives ??= ObjectiveProfile.CreateDefaults();
            preferences.Objectives = preferences.Objectives
                .Where(objective => objective is not null && objective.Magnification > 0 &&
                    (!objective.NumericalAperture.HasValue ||
                     (double.IsFinite(objective.NumericalAperture.Value) && objective.NumericalAperture.Value > 0)) &&
                    (!objective.WorkingDistanceMm.HasValue ||
                     (double.IsFinite(objective.WorkingDistanceMm.Value) && objective.WorkingDistanceMm.Value > 0)))
                .GroupBy(objective => objective.Magnification)
                .Select(group => group.First())
                .OrderBy(objective => objective.Magnification)
                .ToList();
            if (preferences.Objectives.Count == 0)
                preferences.Objectives = ObjectiveProfile.CreateDefaults();
            if (!Enum.IsDefined(preferences.MicroscopeType))
                preferences.MicroscopeType = MicroscopeDesignType.Revolver;
            preferences.StereoMagnifications ??= [1, 2, 3, 4, 5, 6];
            preferences.StereoMagnifications = preferences.StereoMagnifications
                .Where(value => value > 0)
                .Distinct()
                .Order()
                .ToList();
            if (preferences.StereoMagnifications.Count == 0)
                preferences.StereoMagnifications = [1, 2, 3, 4, 5, 6];
            preferences.FrontLensMagnifications ??= [0.75, 1.0, 2.0];
            preferences.FrontLensMagnifications = preferences.FrontLensMagnifications
                .Where(value => double.IsFinite(value) && value > 0)
                .Distinct()
                .Order()
                .ToList();
            if (preferences.FrontLensMagnifications.Count == 0)
                preferences.FrontLensMagnifications = [0.75, 1.0, 2.0];
            if (!preferences.FrontLensMagnifications.Contains(preferences.SelectedFrontLensMagnification))
                preferences.SelectedFrontLensMagnification = preferences.FrontLensMagnifications.Contains(1.0)
                    ? 1.0
                    : preferences.FrontLensMagnifications[0];
            bool selectedMagnificationAvailable = preferences.MicroscopeType == MicroscopeDesignType.Revolver
                ? preferences.Objectives.Any(objective => objective.Magnification == preferences.CurrentObjectiveMagnification)
                : preferences.StereoMagnifications.Contains(preferences.CurrentObjectiveMagnification);
            if (!selectedMagnificationAvailable)
                preferences.CurrentObjectiveMagnification = preferences.MicroscopeType == MicroscopeDesignType.Revolver
                    ? preferences.Objectives[0].Magnification
                    : preferences.StereoMagnifications[0];
            if (preferences.CMountMagnification is { } cMount &&
                (!double.IsFinite(cMount) || cMount < 0.30 || cMount > 2.50))
                preferences.CMountMagnification = null;
            if (preferences.MeasurementSignificantDigits is < 2 or > 4)
                preferences.MeasurementSignificantDigits = 2;
            if (!MeasurementSettingsDraft.LineColors.Any(option =>
                string.Equals(option.Hex, preferences.MeasurementLineColorHex, StringComparison.OrdinalIgnoreCase)))
                preferences.MeasurementLineColorHex = "#FFFFFF00";
            if (!double.IsFinite(preferences.ScaleBarLengthMicrometers) ||
                preferences.ScaleBarLengthMicrometers < 0.01 || preferences.ScaleBarLengthMicrometers > 1_000_000)
                preferences.ScaleBarLengthMicrometers = 10;
            if (!Enum.IsDefined(preferences.MeasurementResultFileFormat))
                preferences.MeasurementResultFileFormat = MeasurementResultFormat.Markdown;
            if (preferences.StartupExposureMs is { } exposure &&
                (!double.IsFinite(exposure) || exposure <= 0 || exposure > 10_000))
                preferences.StartupExposureMs = null;
            if (preferences.StartupGain is { } gain &&
                (!double.IsFinite(gain) || gain < 0 || gain > 10_000))
                preferences.StartupGain = null;
            if (!double.IsFinite(preferences.StartupExposureMinMs) || preferences.StartupExposureMinMs <= 0)
                preferences.StartupExposureMinMs = 0.1;
            if (!double.IsFinite(preferences.StartupExposureMaxMs) ||
                preferences.StartupExposureMaxMs <= preferences.StartupExposureMinMs)
                preferences.StartupExposureMaxMs = 2000;
            if (!double.IsFinite(preferences.StartupGainMin) || preferences.StartupGainMin < 0)
                preferences.StartupGainMin = 100;
            if (!double.IsFinite(preferences.StartupGainMax) || preferences.StartupGainMax <= preferences.StartupGainMin)
                preferences.StartupGainMax = Math.Max(500, preferences.StartupGainMin + 1);
            preferences.EdfMaxFramesLow = EdfCaptureProfile.ClampFrames(preferences.EdfMaxFramesLow, highResolution: false);
            preferences.EdfMaxFramesHigh = EdfCaptureProfile.ClampFrames(preferences.EdfMaxFramesHigh, highResolution: true);
            preferences.EdfIntervalLowMs = EdfCaptureProfile.SnapInterval(preferences.EdfIntervalLowMs);
            preferences.EdfIntervalHighMs = EdfCaptureProfile.SnapInterval(preferences.EdfIntervalHighMs);
            if (preferences.EdfResolution is { } edfResolution && (edfResolution.Width <= 0 || edfResolution.Height <= 0))
                preferences.EdfResolution = null;
            preferences.Calibrations ??= [];
            if (migratedCalibrationRecords || importedLegacy)
            {
                try { preferences.Save(); } catch { /* keep loaded settings even if the profile cannot be persisted */ }
            }
            return preferences;
        }
        catch
        {
            return new AppPreferences { _storagePath = profilePath };
        }
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    public sealed class LegacyCalibrationSettingsEntry
    {
        public LegacyCalibrationSettingsEntry() { }
        public int ObjectiveMagnification { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double MicrometersPerPixel { get; set; }
        public DateTimeOffset CalibratedAt { get; set; }
    }

    public void Save()
    {
        SerializedCalibrations = Calibrations.Select(record => JsonSerializer.SerializeToElement(record)).ToList();
        string path = _storagePath ?? ProfilePreferencesPath("default");
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, path, overwrite: true);
    }
}

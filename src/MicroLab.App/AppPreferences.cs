using System.IO;
using System.Text.Json;
using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Recording;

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
    private string? _storagePath;

    public AppPreferences() { }

    public string SessionDirectory { get; set; } = DefaultSessionDirectory;
    public string VideoDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "video");
    public bool VideoDirectoryIsCustom { get; set; }
    public string WorkingDirectory { get; set; } = DefaultWorkingDirectory;
    public string SnapshotPrefix { get; set; } = "snap";
    public string SessionPrefix { get; set; } = "S";
    public ImageFileFormat SnapshotFormat { get; set; } = ImageFileFormat.Png;
    public int MaximumRecentFiles { get; set; } = 10;
    public List<string> RecentFiles { get; set; } = [];
    public VideoCodec RecordingCodec { get; set; } = VideoCodec.H264;
    public double RecordingFps { get; set; }
    public double CurrentObjectiveMagnification { get; set; } = 4.0;
    public List<double> StereoMagnifications { get; set; } = [0.65, 1, 2, 3, 4, 5, 6];
    public List<double> FrontLensMagnifications { get; set; } = [0.75, 1.0, 2.0];
    public double SelectedFrontLensMagnification { get; set; } = 1.0;
    public double? CMountMagnification { get; set; }
    public string MicroscopeModel { get; set; } = string.Empty;
    public int MeasurementSignificantDigits { get; set; } = 2;
    public string MeasurementLineColorHex { get; set; } = "#FFFFFF00";
    public double ScaleBarLengthMicrometers { get; set; } = 10;
    public bool DuplicateLinearDimensionsInPixels { get; set; } = true;
    public MeasurementResultFormat MeasurementResultFileFormat { get; set; } = MeasurementResultFormat.Markdown;
    public string? CameraProvider { get; set; }
    public string? CameraId { get; set; }
    public List<RegisteredCamera> RegisteredCameras { get; set; } = [];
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
    public int EdfCountdownCount { get; set; } = 5;
    public int EdfCountdownIntervalMs { get; set; } = 1000;
    public bool EdfShowDebugInfo { get; set; }
    public bool EdfDeleteStackFramesOnNewSession { get; set; }
    public Resolution? VideoResolution { get; set; }
    public Resolution? PhotoResolution { get; set; }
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
            preferences.MaximumRecentFiles = Math.Clamp(preferences.MaximumRecentFiles, 1, 15);
            preferences.RecentFiles ??= [];
            preferences.RegisteredCameras ??= [];
            if (!Enum.IsDefined(preferences.RecordingCodec))
                preferences.RecordingCodec = VideoCodec.H264;
            if (!double.IsFinite(preferences.RecordingFps) || preferences.RecordingFps < 0)
                preferences.RecordingFps = 0;
            preferences.StereoMagnifications ??= [0.65, 1, 2, 3, 4, 5, 6];
            preferences.StereoMagnifications = preferences.StereoMagnifications
                .Where(value => value > 0)
                .Distinct()
                .Order()
                .ToList();
            if (preferences.StereoMagnifications.Count == 0)
                preferences.StereoMagnifications = [0.65, 1, 2, 3, 4, 5, 6];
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
            if (!preferences.StereoMagnifications.Contains(preferences.CurrentObjectiveMagnification))
                preferences.CurrentObjectiveMagnification = preferences.StereoMagnifications[0];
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
            preferences.EdfCountdownCount = Math.Clamp(preferences.EdfCountdownCount, 3, 10);
            int countdownInterval = Math.Clamp(preferences.EdfCountdownIntervalMs, 200, 1000);
            preferences.EdfCountdownIntervalMs = (int)Math.Round(
                countdownInterval / 100.0, MidpointRounding.AwayFromZero) * 100;
            if (preferences.EdfResolution is { } edfResolution && (edfResolution.Width <= 0 || edfResolution.Height <= 0))
                preferences.EdfResolution = null;
            if (importedLegacy)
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

    public void Save()
    {
        string path = _storagePath ?? ProfilePreferencesPath("default");
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, path, overwrite: true);
    }
}

internal sealed record RegisteredCamera(string Provider, string Model, string SerialNumber, DateTimeOffset RegisteredAt);

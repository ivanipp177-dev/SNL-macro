using System.IO;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicroLab.Capture;
using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Recording;
using MicroLab.Wpf;
using Microsoft.Extensions.Logging;

using MicroLab.Measurement;
using CalibrationRecordModel = MicroLab.Calibration.CalibrationRecord;

namespace MicroLab.App;

public sealed record RecentFileEntry(string FullPath, string DisplayName);

public sealed partial class MainViewModel
{
    private void LoadRecentFiles()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in (_preferences.RecentFiles ?? []).Take(15))
        {
            try
            {
                string fullPath = Path.GetFullPath(path);
                if (!File.Exists(fullPath) || !seen.Add(fullPath)) continue;
                RecentFiles.Add(new RecentFileEntry(fullPath, Path.GetFileName(fullPath)));
                if (RecentFiles.Count >= Math.Clamp(_preferences.MaximumRecentFiles, 1, 15)) break;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Ignore invalid paths left by removed files or old settings.
            }
        }
        _preferences.RecentFiles = RecentFiles.Select(item => item.FullPath).ToList();
    }

    private void AddRecentFile(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) return;
        for (int i = RecentFiles.Count - 1; i >= 0; i--)
            if (string.Equals(RecentFiles[i].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                RecentFiles.RemoveAt(i);
        RecentFiles.Insert(0, new RecentFileEntry(fullPath, Path.GetFileName(fullPath)));
        TrimRecentFilesToLimit();
        PersistRecentFiles();
    }

    private void TrimRecentFilesToLimit()
    {
        int maximum = Math.Clamp(_preferences.MaximumRecentFiles, 1, 15);
        while (RecentFiles.Count > maximum) RecentFiles.RemoveAt(RecentFiles.Count - 1);
        OnPropertyChanged(nameof(HasRecentFiles));
        _preferences.RecentFiles = RecentFiles.Select(item => item.FullPath).ToList();
    }

    private void PersistRecentFiles()
    {
        _preferences.RecentFiles = RecentFiles.Select(item => item.FullPath).ToList();
        _preferences.Save();
        OnPropertyChanged(nameof(HasRecentFiles));
    }

    [RelayCommand]
    private void OpenRecentFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (!File.Exists(path))
        {
            RemoveRecentFile(path);
            Status = "Недавний файл больше не найден: " + Path.GetFileName(path);
            return;
        }
        try { OpenImage(path); }
        catch (Exception ex)
        {
            Warning = "Не удалось открыть недавний файл: " + ex.Message;
            Status = Warning;
        }
    }

    private void RemoveRecentFile(string path)
    {
        for (int i = RecentFiles.Count - 1; i >= 0; i--)
            if (string.Equals(RecentFiles[i].FullPath, path, StringComparison.OrdinalIgnoreCase))
                RecentFiles.RemoveAt(i);
        PersistRecentFiles();
    }
    public void OpenMarkdownReport(string path)
    {
        string fullPath = Path.GetFullPath(path);
        MarkdownReportTab? open = WorkspaceTabs.OfType<MarkdownReportTab>()
            .FirstOrDefault(tab => string.Equals(Path.GetFullPath(tab.Path), fullPath, StringComparison.OrdinalIgnoreCase));
        if (open is not null)
        {
            SelectedWorkspaceTab = open;
            Status = "Отчёт уже открыт: " + Path.GetFileName(fullPath);
            return;
        }
        string markdown = File.ReadAllText(fullPath);
        var reportTab = new MarkdownReportTab(fullPath, markdown);
        WorkspaceTabs.Add(reportTab);
        SelectedWorkspaceTab = reportTab;
        Status = "Открыт отчёт: " + Path.GetFileName(fullPath);
    }

    public void OpenImage(string path)
    {
        string fullPath = Path.GetFullPath(path);
        SnapshotTab? alreadyOpen = WorkspaceTabs.OfType<SnapshotTab>()
            .FirstOrDefault(tab => string.Equals(Path.GetFullPath(tab.Path), fullPath, StringComparison.OrdinalIgnoreCase));
        if (alreadyOpen is not null)
        {
            SelectedWorkspaceTab = alreadyOpen;
            AddRecentFile(fullPath);
            Status = "Файл уже открыт: " + Path.GetFileName(fullPath);
            return;
        }

        ImageDocumentMetadata? metadata = ImageSidecarStore.Load(fullPath);
        string imageSourcePath = ResolveCleanImagePath(fullPath, metadata) ?? fullPath;
        if (metadata?.GraphicsFlattened == true && imageSourcePath == fullPath)
            Warning = "Не найден исходный снимок для этого файла с наложенной графикой; отображается сохранённая копия.";
        var image = LoadImage(imageSourcePath);
        if (metadata is not null)
        {
            if (metadata.ImageWidth <= 0) metadata.ImageWidth = image.PixelWidth;
            if (metadata.ImageHeight <= 0) metadata.ImageHeight = image.PixelHeight;
        }
        var tab = new SnapshotTab(fullPath, image, metadata)
        {
            ProcessingSummary = metadata?.ProcessingDescription,
            ShowProcessingDetails = !string.IsNullOrWhiteSpace(metadata?.ProcessingDescription),
        };
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SnapshotTab.ZoomFactor) && ReferenceEquals(SelectedWorkspaceTab, tab))
                OnPropertyChanged(nameof(SelectedImageInfo));
        };
        if (metadata is { ObjectiveMagnification: > 0 } &&
            _preferences.StereoMagnifications.Contains(metadata.ObjectiveMagnification))
            CurrentObjectiveMagnification = metadata.ObjectiveMagnification;
        if (metadata is not null)
        {
            foreach (var figure in metadata.Measurements)
                tab.Measurements.Add(figure);
            if (metadata.ScaleBar is { } scaleBar)
            {
                tab.ScaleBarVisible = scaleBar.Visible;
                if (scaleBar.X is { } x && scaleBar.Y is { } y)
                    tab.ScaleBarPosition = new Point(x, y);
            }
        }
        WorkspaceTabs.Add(tab);
        SelectedWorkspaceTab = tab;
        AddRecentFile(fullPath);
        RecordSessionEvent("file", "Открыто изображение: " + fullPath);
        Status = "Открыто: " + Path.GetFileName(fullPath);
    }

    public string SaveSelected(string? targetPath = null, bool overlayGraphics = false)
    {
        if (SelectedWorkspaceTab is SnapshotTab snapshot)
            return SaveSnapshot(snapshot, targetPath, overlayGraphics);
        if (SelectedWorkspaceTab is LivePreviewTab)
            return SaveCurrentFrame(targetPath, overlayGraphics);
        throw new InvalidOperationException("Нет активной вкладки для сохранения.");
    }

    private string SaveCurrentFrame(string? targetPath = null, bool overlayGraphics = false)
    {
        ApplySettings();
        using var frameLease = _session.CapturePhotoFrame();
        var frame = frameLease.Frame;
        string path;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            string directory = string.IsNullOrWhiteSpace(_session.Settings.SnapshotDirectory)
                ? _session.Settings.OutputDirectory
                : _session.Settings.SnapshotDirectory;
            string prefix = new string(_preferences.SnapshotPrefix
                .Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim();
            if (string.IsNullOrWhiteSpace(prefix)) prefix = "snap";
            path = Path.Combine(directory, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}{SnapshotExtension}");
        }
        else
        {
            path = Path.GetFullPath(targetPath);
        }

        BitmapSource originalImage = CreateFrameBitmap(frame);
        WorkspaceTab? sourceTab = SelectedWorkspaceTab is LivePreviewTab ? SelectedWorkspaceTab : null;
        bool shouldFlatten = overlayGraphics && sourceTab is not null &&
            (sourceTab.Measurements.Count > 0 || sourceTab.ScaleBarVisible);
        BitmapSource imageToSave = shouldFlatten
            ? ComposeOverlay(originalImage, sourceTab!)
            : originalImage;
        string? originalCompanion = null;
        if (shouldFlatten)
        {
            originalCompanion = FindOriginalCompanionPath(path);
            SaveBitmap(originalImage, originalCompanion);
        }
        SaveBitmap(imageToSave, path);
        var metadata = CreateImageDocumentMetadata(path, sourceTab, frame.Width, frame.Height, frame);
        if (originalCompanion is not null)
        {
            metadata.GraphicsFlattened = true;
            metadata.OriginalImageFileName = Path.GetFileName(originalCompanion);
        }
        ImageSidecarStore.Save(path, metadata);
        OpenImage(path);
        RecordSessionEvent("snapshot", "Снимок сохранён: " + path);
        Status = "Снимок сохранён: " + Path.GetFileName(path);
        return path;
    }

    private static BitmapSource CreateFrameBitmap(Frame frame)
    {
        var format = frame.Format switch
        {
            MicroLab.Core.PixelFormat.Gray8 => System.Windows.Media.PixelFormats.Gray8,
            MicroLab.Core.PixelFormat.Bgr24 => System.Windows.Media.PixelFormats.Bgr24,
            _ => System.Windows.Media.PixelFormats.Bgr32,
        };
        var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, format, null, frame.Data, frame.Stride);
        bitmap.Freeze();
        return bitmap;
    }

    private string SaveSnapshot(SnapshotTab snapshot, string? targetPath, bool overlayGraphics)
    {
        string path = Path.GetFullPath(targetPath ?? snapshot.Path);
        bool samePath = string.Equals(Path.GetFullPath(snapshot.Path), path, StringComparison.OrdinalIgnoreCase);
        bool shouldFlatten = overlayGraphics && (snapshot.Measurements.Count > 0 || snapshot.ScaleBarVisible);
        string? originalCompanion = null;
        if (shouldFlatten)
        {
            string? existingOriginal = ResolveCleanImagePath(snapshot.Path, snapshot.Metadata);
            originalCompanion = existingOriginal is not null && samePath
                ? existingOriginal
                : FindOriginalCompanionPath(path, snapshot);
            string sourceImagePath = ResolveCleanImagePath(snapshot.Path, snapshot.Metadata) ?? snapshot.Path;
            if (!string.Equals(Path.GetFullPath(sourceImagePath), Path.GetFullPath(originalCompanion), StringComparison.OrdinalIgnoreCase))
            {
                if (existingOriginal is not null &&
                    string.Equals(Path.GetExtension(existingOriginal), Path.GetExtension(originalCompanion), StringComparison.OrdinalIgnoreCase))
                    File.Copy(existingOriginal, originalCompanion, overwrite: false);
                else
                    SaveBitmap(snapshot.Image, originalCompanion);
            }
            SaveBitmap(ComposeOverlay(snapshot.Image, snapshot), path);
        }
        else if (!samePath || snapshot.Metadata?.GraphicsFlattened == true || !File.Exists(path))
        {
            string? sourcePath = ResolveCleanImagePath(snapshot.Path, snapshot.Metadata) ?? snapshot.Path;
            if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) &&
                File.Exists(sourcePath) &&
                string.Equals(Path.GetExtension(sourcePath), Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
                File.Copy(sourcePath, path, overwrite: true);
            else
                SaveBitmap(snapshot.Image, path);
        }

        var metadata = CreateImageDocumentMetadata(path, snapshot, snapshot.Image.PixelWidth,
            snapshot.Image.PixelHeight, frame: null);
        metadata.GraphicsFlattened = originalCompanion is not null;
        metadata.OriginalImageFileName = originalCompanion is null ? null : Path.GetFileName(originalCompanion);
        ImageSidecarStore.Save(path, metadata);
        snapshot.Metadata = metadata;
        if (!samePath) OpenImage(path);
        else AddRecentFile(path);
        Status = shouldFlatten
            ? "Снимок сохранён с наложенной графикой: " + Path.GetFileName(path)
            : "Снимок и измерения сохранены: " + Path.GetFileName(path);
        RecordSessionEvent("file", "Изображение и данные сохранены: " + path);
        return path;
    }

    private static string? ResolveCleanImagePath(string imagePath, ImageDocumentMetadata? metadata)
    {
        if (metadata is not { GraphicsFlattened: true, OriginalImageFileName: { Length: > 0 } fileName } ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
            return null;
        string imageDirectory = Path.GetDirectoryName(Path.GetFullPath(imagePath))!;
        string candidate = Path.GetFullPath(Path.Combine(imageDirectory, fileName));
        if (string.Equals(candidate, Path.GetFullPath(imagePath), StringComparison.OrdinalIgnoreCase))
            return null;
        return File.Exists(candidate) ? candidate : null;
    }

    private static string FindOriginalCompanionPath(string outputPath, SnapshotTab? snapshot = null)
    {
        string fullOutputPath = Path.GetFullPath(outputPath);
        string? existingOriginal = snapshot is null ? null : ResolveCleanImagePath(snapshot.Path, snapshot.Metadata);
        string directory = Path.GetDirectoryName(fullOutputPath)!;
        string stem = Path.GetFileNameWithoutExtension(fullOutputPath);
        string extension = Path.GetExtension(fullOutputPath);
        for (int suffix = 1; ; suffix++)
        {
            string name = suffix == 1 ? $"{stem}.original{extension}" : $"{stem}.original-{suffix}{extension}";
            string candidate = Path.Combine(directory, name);
            if (existingOriginal is not null &&
                string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(existingOriginal), StringComparison.OrdinalIgnoreCase))
                return candidate;
            if (!File.Exists(candidate)) return candidate;
        }
    }

    private BitmapSource ComposeOverlay(BitmapSource image, WorkspaceTab tab, double labelFontSize = 13,
        double annotationScale = 1)
    {
        if (tab.Measurements.Count == 0 && !tab.ScaleBarVisible) return image;
        double objective = tab is SnapshotTab snapshotWithMetadata &&
            snapshotWithMetadata.Metadata is { ObjectiveMagnification: > 0 } metadata
                ? metadata.ObjectiveMagnification
                : CurrentObjectiveMagnification;
        var lookup = FindCalibrationLookup(image.PixelWidth, image.PixelHeight, objective,
            (tab as SnapshotTab)?.Metadata,
            (tab as SnapshotTab)?.Metadata?.CalibrationKey?.CameraId ??
            (tab as SnapshotTab)?.Metadata?.Camera?.DeviceId ?? _session.Camera?.Info.Id ?? SelectedCamera?.Id);
        double micrometersPerPixel = ToUniformScale(lookup.Scale);
        return MeasurementOverlayRenderer.Compose(image, tab, micrometersPerPixel,
            MeasurementLineColor, MeasurementSignificantDigits, ScaleBarLengthMicrometers,
            labelFontSize, annotationScale, DuplicateLinearDimensionsInPixels);
    }

    private ImageDocumentMetadata CreateImageDocumentMetadata(
        string path, WorkspaceTab? tab, int width, int height, Frame? frame)
    {
        var savedMetadata = (tab as SnapshotTab)?.Metadata;
        double objective = savedMetadata is { ObjectiveMagnification: > 0 }
            ? savedMetadata.ObjectiveMagnification
            : CurrentObjectiveMagnification;
        var lookup = FindCalibrationLookup(width, height, objective, savedMetadata,
            savedMetadata?.CalibrationKey?.CameraId ?? savedMetadata?.Camera?.DeviceId ??
            _session.Camera?.Info.Id ?? SelectedCamera?.Id);

        CameraSettingsSnapshot? camera = savedMetadata?.Camera;
        if (frame is not null)
        {
            var controls = _session.Camera?.Controls;
            camera = new CameraSettingsSnapshot(
                SelectedCamera?.Provider,
                SelectedCamera?.Id,
                SelectedCamera?.Name,
                frame.Width,
                frame.Height,
                frame.Format,
                frame.Timestamp,
                controls?.AutoExposure,
                controls is null ? null : controls.ExposureTimeUs / 1000.0,
                controls is null ? null : controls.Gain);
        }

        ScaleBarSnapshot? scaleBar = tab is null ? null : new ScaleBarSnapshot(
            tab.ScaleBarVisible, tab.ScaleBarPosition?.X, tab.ScaleBarPosition?.Y, ScaleBarLengthMicrometers);
        return new ImageDocumentMetadata
        {
            ImageFileName = Path.GetFileName(path),
            SampleDescription = savedMetadata?.SampleDescription ?? string.Empty,
            ImageWidth = width,
            ImageHeight = height,
            SavedAt = DateTimeOffset.Now,
            ObjectiveMagnification = objective,
            MicrometersPerPixelX = lookup.Scale?.MicrometersPerPixelX,
            MicrometersPerPixelY = lookup.Scale?.MicrometersPerPixelY,
            CalibrationScaleIsAuthoritative = savedMetadata?.CalibrationScaleIsAuthoritative ?? false,
            ProcessingDescription = savedMetadata?.ProcessingDescription,
            CalibrationKey = lookup.Key ?? (savedMetadata?.CalibrationScaleIsAuthoritative == true
                ? savedMetadata.CalibrationKey : null),
            CalibrationReferenceKey = savedMetadata?.CalibrationReferenceKey,
            Camera = camera,
            Measurements = tab?.Measurements.ToList() ?? [],
            ScaleBar = scaleBar,
        };
    }

    private static BitmapImage LoadImage(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(Path.GetFullPath(path));
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static void SaveBitmap(BitmapSource image, string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        BitmapEncoder encoder = extension switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder(),
            ".bmp" => new BmpBitmapEncoder(),
            ".tif" or ".tiff" => new TiffBitmapEncoder(),
            _ => new PngBitmapEncoder(),
        };
        encoder.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }

    [RelayCommand]
    private void CloseSnapshotTab(WorkspaceTab? tab)
    {
        if (tab is not (SnapshotTab or MethodInstructionTab or MarkdownReportTab) || !WorkspaceTabs.Contains(tab)) return;
        int index = WorkspaceTabs.IndexOf(tab);
        WorkspaceTabs.Remove(tab);
        if (ReferenceEquals(SelectedWorkspaceTab, tab))
            SelectedWorkspaceTab = WorkspaceTabs[Math.Clamp(index - 1, 0, WorkspaceTabs.Count - 1)];
    }

    public string DefaultSaveDirectory =>
        _sessionService.IsActive && _sessionService.Current is { } current &&
        !string.IsNullOrWhiteSpace(current.Record.Folder)
            ? current.Record.Folder
            : WorkingDirectory;

    public void RevealFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not open folder {Folder}", folder);
        }
    }

    public FilesSettingsDraft CreateFilesSettingsDraft() => new(
        _identity.UserName,
        _preferences.SessionDirectory,
        _preferences.SessionPrefix,
        _preferences.SnapshotPrefix,
        _preferences.WorkingDirectory,
        _preferences.VideoDirectory,
        _preferences.SnapshotFormat,
        _preferences.MaximumRecentFiles);

    public void ApplyFilesSettings(FilesSettingsDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.SessionDirectory) || string.IsNullOrWhiteSpace(draft.WorkingDirectory) ||
            string.IsNullOrWhiteSpace(draft.VideoDirectory))
            throw new InvalidOperationException("Укажите папку сеансов, видеозаписей и рабочую папку.");
        string sessionDirectory = Path.GetFullPath(draft.SessionDirectory.Trim());
        string workingDirectory = Path.GetFullPath(draft.WorkingDirectory.Trim());
        string videoDirectory = Path.GetFullPath(draft.VideoDirectory.Trim());
        string prefix = draft.SnapshotPrefix.Trim();
        string sessionPrefix = MicroLab.Session.SessionFolderName.Sanitize(draft.SessionPrefix);
        if (string.IsNullOrWhiteSpace(prefix) || prefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException("Укажите префикс имени файла без недопустимых символов.");
        if (!Enum.IsDefined(draft.SnapshotFormat))
            throw new InvalidOperationException("Выбран неизвестный формат сохранения.");
        if (draft.MaximumRecentFiles is < 1 or > 15)
            throw new InvalidOperationException("Максимум недавних файлов должен быть от 1 до 15.");

        _preferences.SessionDirectory = sessionDirectory;
        _preferences.SessionPrefix = sessionPrefix;
        _preferences.WorkingDirectory = workingDirectory;
        _preferences.VideoDirectory = videoDirectory;
        _preferences.VideoDirectoryIsCustom = true;
        OutputDirectory = videoDirectory;
        _session.Settings.OutputDirectory = videoDirectory;
        _preferences.SnapshotPrefix = prefix;
        _preferences.SnapshotFormat = draft.SnapshotFormat;
        _preferences.MaximumRecentFiles = draft.MaximumRecentFiles;
        TrimRecentFilesToLimit();
        if (!_sessionService.IsActive)
            _session.Settings.SnapshotDirectory = sessionDirectory;
        _session.Settings.SnapshotPrefix = prefix;
        _preferences.Save();
    }

    public string WorkingDirectory => _preferences.WorkingDirectory;
    public string SnapshotPrefix => _preferences.SnapshotPrefix;
    public ImageFileFormat SnapshotFormat => _preferences.SnapshotFormat;
    public string SnapshotExtension => SnapshotFormat switch
    {
        ImageFileFormat.Jpeg => ".jpg",
        ImageFileFormat.Bmp => ".bmp",
        ImageFileFormat.Tiff => ".tiff",
        _ => ".png",
    };
    public int SnapshotFormatFilterIndex => (int)SnapshotFormat + 1;

}

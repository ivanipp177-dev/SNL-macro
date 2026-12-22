using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using MicroLab.Session;

namespace MicroLab.App;

public sealed record ImageFormatOption(ImageFileFormat Format, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class FilesSettingsDraft : ObservableObject
{
    public FilesSettingsDraft(
        string userName,
        string sessionDirectory,
        string sessionPrefix,
        string snapshotPrefix,
        string workingDirectory,
        string videoDirectory,
        ImageFileFormat snapshotFormat,
        int maximumRecentFiles)
    {
        UserName = userName;
        _sessionDirectory = sessionDirectory;
        _sessionPrefix = sessionPrefix;
        _snapshotPrefix = snapshotPrefix;
        _workingDirectory = workingDirectory;
        _videoDirectory = videoDirectory;
        _snapshotFormat = snapshotFormat;
        _maximumRecentFiles = Math.Clamp(maximumRecentFiles, 1, 15);
        RecentFileCountOptions = Enumerable.Range(1, 15).ToArray();
        Formats =
        [
            new ImageFormatOption(ImageFileFormat.Png, "PNG (*.png)"),
            new ImageFormatOption(ImageFileFormat.Jpeg, "JPEG (*.jpg)"),
            new ImageFormatOption(ImageFileFormat.Bmp, "BMP (*.bmp)"),
            new ImageFormatOption(ImageFileFormat.Tiff, "TIFF (*.tiff)"),
        ];
    }

    partial void OnSessionDirectoryChanged(string value) => OnPropertyChanged(nameof(SessionFolderExample));
    partial void OnSessionPrefixChanged(string value) => OnPropertyChanged(nameof(SessionFolderExample));

    private string BuildSessionFolderExample()
    {
        try
        {
            string name = SessionFolderName.Next(SessionDirectory, SessionPrefix, DateOnly.FromDateTime(DateTime.Now));
            return string.IsNullOrWhiteSpace(SessionDirectory) ? name : Path.Combine(SessionDirectory, name);
        }
        catch
        {
            return SessionFolderName.Next(string.Empty, SessionPrefix, DateOnly.FromDateTime(DateTime.Now));
        }
    }

    public string UserName { get; }
    public IReadOnlyList<ImageFormatOption> Formats { get; }
    public IReadOnlyList<int> RecentFileCountOptions { get; }
    public string SessionFolderExample => BuildSessionFolderExample();

    [ObservableProperty] private string _sessionDirectory;
    [ObservableProperty] private string _sessionPrefix;
    [ObservableProperty] private string _snapshotPrefix;
    [ObservableProperty] private string _workingDirectory;
    [ObservableProperty] private string _videoDirectory;
    [ObservableProperty] private ImageFileFormat _snapshotFormat;
    [ObservableProperty] private int _maximumRecentFiles = 10;
}

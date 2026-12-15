using CommunityToolkit.Mvvm.ComponentModel;

namespace MicroLab.App;

public sealed record ImageFormatOption(ImageFileFormat Format, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class FilesSettingsDraft : ObservableObject
{
    public FilesSettingsDraft(
        string sessionDirectory,
        string snapshotPrefix,
        string workingDirectory,
        string shineStackerPythonExecutable,
        ImageFileFormat snapshotFormat)
    {
        _sessionDirectory = sessionDirectory;
        _snapshotPrefix = snapshotPrefix;
        _workingDirectory = workingDirectory;
        _shineStackerPythonExecutable = shineStackerPythonExecutable;
        _snapshotFormat = snapshotFormat;
        Formats =
        [
            new ImageFormatOption(ImageFileFormat.Png, "PNG (*.png)"),
            new ImageFormatOption(ImageFileFormat.Jpeg, "JPEG (*.jpg)"),
            new ImageFormatOption(ImageFileFormat.Bmp, "BMP (*.bmp)"),
            new ImageFormatOption(ImageFileFormat.Tiff, "TIFF (*.tiff)"),
        ];
    }

    public IReadOnlyList<ImageFormatOption> Formats { get; }

    [ObservableProperty] private string _sessionDirectory;
    [ObservableProperty] private string _snapshotPrefix;
    [ObservableProperty] private string _workingDirectory;
    [ObservableProperty] private string _shineStackerPythonExecutable;
    [ObservableProperty] private ImageFileFormat _snapshotFormat;
}

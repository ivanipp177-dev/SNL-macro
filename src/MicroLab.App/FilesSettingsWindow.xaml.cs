using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace MicroLab.App;

public partial class FilesSettingsWindow : Window
{
    public FilesSettingsWindow(FilesSettingsDraft settings)
    {
        InitializeComponent();
        Settings = settings;
        DataContext = settings;
    }

    public FilesSettingsDraft Settings { get; }

    private void BrowseSessionFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Папка для снимков",
            InitialDirectory = ExistingDirectory(Settings.SessionDirectory),
        };
        if (dialog.ShowDialog(this) == true) Settings.SessionDirectory = dialog.FolderName;
    }

    private void BrowseWorkingFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Рабочая папка",
            InitialDirectory = ExistingDirectory(Settings.WorkingDirectory),
        };
        if (dialog.ShowDialog(this) == true) Settings.WorkingDirectory = dialog.FolderName;
    }

    private void BrowseShinePython_Click(object sender, RoutedEventArgs e)
    {
        string current = Settings.ShineStackerPythonExecutable;
        var dialog = new OpenFileDialog
        {
            Title = "Python с установленным Shine Stacker",
            Filter = "Python interpreter (python.exe)|python.exe;python3.exe|Executable files (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = File.Exists(current)
                ? Path.GetDirectoryName(Path.GetFullPath(current))!
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
        if (dialog.ShowDialog(this) == true)
            Settings.ShineStackerPythonExecutable = dialog.FileName;
    }

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private static string ExistingDirectory(string path) =>
        Directory.Exists(path) ? path : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
}

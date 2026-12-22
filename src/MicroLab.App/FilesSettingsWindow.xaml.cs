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
            Title = "Родительская папка сеансов",
            InitialDirectory = ExistingDirectory(Settings.SessionDirectory),
        };
        if (dialog.ShowDialog(this) == true) Settings.SessionDirectory = dialog.FolderName;
    }

    private void BrowseVideoFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Папка видеозаписей",
            InitialDirectory = ExistingDirectory(Settings.VideoDirectory),
        };
        if (dialog.ShowDialog(this) == true) Settings.VideoDirectory = dialog.FolderName;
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

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private static string ExistingDirectory(string path) =>
        Directory.Exists(path) ? path : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
}

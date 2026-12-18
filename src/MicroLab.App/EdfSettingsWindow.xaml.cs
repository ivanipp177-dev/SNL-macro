using System.Windows;

namespace MicroLab.App;

public partial class EdfSettingsWindow : Window
{
    public EdfSettingsWindow(EdfSettingsDraft settings)
    {
        InitializeComponent();
        Settings = settings;
        DataContext = settings;
    }

    public EdfSettingsDraft Settings { get; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Settings.Normalize();
        DialogResult = true;
    }
}

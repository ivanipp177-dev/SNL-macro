using System.IO;
using System.Windows;

namespace MicroLab.App;

public partial class SessionContinueWindow : Window
{
    public SessionContinueWindow(string folder)
    {
        InitializeComponent();
        string name = Path.GetFileName(folder);
        PromptText.Text = $"Сегодня уже есть сеанс {name}. Папка не пустая. Продолжить её или открыть новую?";
        FolderText.Text = folder;
    }

    public bool ContinueExisting { get; private set; }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        ContinueExisting = true;
        DialogResult = true;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        ContinueExisting = false;
        DialogResult = false;
    }
}

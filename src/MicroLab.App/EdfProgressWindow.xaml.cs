using System.Windows;
using MicroLab.Imaging;

namespace MicroLab.App;

public partial class EdfProgressWindow : Window
{
    private readonly Action _cancel;
    private bool _cancelRequested;

    public EdfProgressWindow(Action cancel)
    {
        _cancel = cancel ?? throw new ArgumentNullException(nameof(cancel));
        InitializeComponent();
    }

    public void UpdateProgress(ShineStackerProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (!IsLoaded || !IsVisible) return;
        ProgressBar.IsIndeterminate = false;
        ProgressBar.Value = Math.Clamp(progress.Percent, 0, 100);
        PhaseText.Text = progress.Message;
        PercentText.Text = progress.Total > 0
            ? $"{Math.Clamp(progress.Percent, 0, 100)}%  ({progress.Completed}/{progress.Total})"
            : $"{Math.Clamp(progress.Percent, 0, 100)}%";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cancelRequested) return;
        _cancelRequested = true;
        _cancel();
        PhaseText.Text = "Останавливаю обработку и очищаю временные файлы…";
        PercentText.Text = "Ожидание остановки процесса";
        ProgressBar.IsIndeterminate = true;
        if (sender is System.Windows.Controls.Button button)
        {
            button.IsEnabled = false;
            button.Content = "Отмена…";
        }
    }
}

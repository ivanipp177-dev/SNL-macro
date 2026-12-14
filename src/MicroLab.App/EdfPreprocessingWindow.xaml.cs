using System.Windows;
using EdfReportData = MicroLab.Imaging.EdfPreprocessingReport;

namespace MicroLab.App;

public partial class EdfPreprocessingWindow : Window
{
    public EdfPreprocessingWindow(EdfReportData report)
    {
        ArgumentNullException.ThrowIfNull(report);
        InitializeComponent();
        SummaryText.Text = report.Summary;
        FramesGrid.ItemsSource = report.Frames;
    }
}

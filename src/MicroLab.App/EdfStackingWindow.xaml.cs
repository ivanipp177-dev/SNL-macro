using System.Windows;
using System.Windows.Media.Imaging;
using MicroLab.Core;
using EdfStackImage = MicroLab.Imaging.EdfStackedImage;

namespace MicroLab.App;

public partial class EdfStackingWindow : Window
{
    public EdfStackingWindow(EdfStackImage result)
    {
        ArgumentNullException.ThrowIfNull(result);
        InitializeComponent();
        var format = result.Format switch
        {
            PixelFormat.Gray8 => System.Windows.Media.PixelFormats.Gray8,
            PixelFormat.Bgr24 => System.Windows.Media.PixelFormats.Bgr24,
            _ => System.Windows.Media.PixelFormats.Bgr32,
        };
        var bitmap = BitmapSource.Create(result.Width, result.Height, 96, 96, format,
            null, result.Pixels, result.Stride);
        bitmap.Freeze();
        StackedImage.Source = bitmap;
        SummaryText.Text =
            $"Кадров в исходном стеке: {result.FrameCount}; использовано для фьюжна: {result.FramesUsed}; " +
            $"опорный по резкости — № {result.ReferenceFrameIndex + 1}; " +
            $"выход {result.Width}×{result.Height}. Результат — отдельная копия.";
    }
}

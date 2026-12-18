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
            $"Метод: {result.MethodName}. Кадров в исходном стеке: {result.FrameCount}; " +
            $"использовано для фьюжна: {result.FramesUsed}; " +
            $"опорный кадр № {result.ReferenceFrameIndex + 1}; " +
            $"выход {result.Width}×{result.Height}. Результат — отдельная копия.";
        DetailsText.Text = result.MethodName.StartsWith("Shine Stacker", StringComparison.OrdinalIgnoreCase)
            ? "Кадры выровнены ShineStacker.Sharp; слияние выполнено пирамидальным методом с уменьшением ореолов. Исходный стек сохранён."
            : "Пробный вариант: локальный выбор резкости с компенсацией сдвига. Исходный стек сохранён.";
    }
}

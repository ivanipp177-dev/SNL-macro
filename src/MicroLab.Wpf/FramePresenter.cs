using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MicroLab.Core;
using MicroLab.Imaging;
using WpfPixelFormats = System.Windows.Media.PixelFormats;

namespace MicroLab.Wpf;

/// <summary>
/// Показывает кадры камеры в WPF. Предпросмотр ограничивает частоту для крупных кадров,
/// а тяжёлая цветокоррекция выполняется вне UI-потока.
/// </summary>
public sealed class FramePresenter : INotifyPropertyChanged, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private ICamera? _camera;
    private WriteableBitmap? _bitmap;
    private ColorAdjustment _colorAdjustment = ColorAdjustment.Neutral;
    private long _lastColorRenderTick;
    private long _lastPreviewDispatchTick;
    private int _pending;
    private int _colorWorkPending;

    public FramePresenter(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher ?? Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    /// <summary>Источник изображения для <c>Image.Source</c>.</summary>
    public ImageSource? Source => _bitmap;

    /// <summary>Номер последнего показанного кадра.</summary>
    public long ShownSequence { get; private set; } = -1;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Устанавливает цветокоррекцию только для отображаемого предпросмотра.</summary>
    public void SetColorAdjustment(ColorAdjustment adjustment)
    {
        if (_colorAdjustment == adjustment) return;
        _colorAdjustment = adjustment;
        if (_camera is not null) QueueRender();
    }

    public void Attach(ICamera? camera)
    {
        if (_camera is not null) _camera.FrameArrived -= OnFrame;
        _camera = camera;
        if (_camera is not null) _camera.FrameArrived += OnFrame;
        else Clear();
    }

    public void Clear()
    {
        _bitmap = null;
        ShownSequence = -1;
        OnPropertyChanged(nameof(Source));
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        long intervalMs = GetPreviewIntervalMs(_camera?.CurrentResolution?.Area ?? 0);
        long previousDispatch = Interlocked.Read(ref _lastPreviewDispatchTick);
        if (intervalMs > 0 && now - previousDispatch < intervalMs) return;
        Interlocked.Exchange(ref _lastPreviewDispatchTick, now);
        QueueRender();
    }

    private void QueueRender()
    {
        // Keep at most one pending dispatcher callback. Background priority prevents a stream
        // of preview updates from starving keyboard/mouse input and other UI work.
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, Render);
    }

    private static long GetPreviewIntervalMs(long pixelCount) => pixelCount switch
    {
        > 8_000_000 => 250,
        > 4_000_000 => 125,
        > 2_000_000 => 60,
        _ => 0,
    };

    private void Render()
    {
        Interlocked.Exchange(ref _pending, 0);
        ICamera? camera = _camera;
        FrameLease? lease = camera?.AcquireLatestFrame();
        if (lease is null) return;

        Frame frame = lease.Frame;
        if (!ReferenceEquals(camera, _camera))
        {
            lease.Dispose();
            return;
        }

        ColorAdjustment adjustment = _colorAdjustment;
        if (adjustment.IsNeutral)
        {
            try
            {
                WriteFrame(frame, frame.Data);
            }
            finally
            {
                lease.Dispose();
            }
            return;
        }

        long pixelCount = (long)frame.Width * frame.Height;
        long intervalMs = Math.Max(GetPreviewIntervalMs(pixelCount), pixelCount switch
        {
            <= 2_000_000 => 60,
            <= 4_000_000 => 120,
            _ => 250,
        });
        long now = Environment.TickCount64;
        if (now - _lastColorRenderTick < intervalMs ||
            Interlocked.CompareExchange(ref _colorWorkPending, 1, 0) != 0)
        {
            lease.Dispose();
            return;
        }
        _lastColorRenderTick = now;

        FrameBufferPool.FrameBufferLease adjustedData;
        try
        {
            adjustedData = FrameBufferPool.Shared.Rent(checked(frame.Stride * frame.Height));
        }
        catch
        {
            lease.Dispose();
            Interlocked.Exchange(ref _colorWorkPending, 0);
            throw;
        }

        _ = Task.Run(() =>
        {
            try
            {
                ColorAdjustmentProcessor.Transform(frame.Data, adjustedData.Buffer, frame.Width, frame.Height,
                    frame.Stride, frame.Format, adjustment);
                DispatcherOperation operation = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    bool staleAdjustment = false;
                    try
                    {
                        staleAdjustment = ReferenceEquals(camera, _camera) && adjustment != _colorAdjustment;
                        if (!staleAdjustment && ReferenceEquals(camera, _camera) && frame.Sequence > ShownSequence)
                            WriteFrame(frame, adjustedData.Buffer);
                    }
                    finally
                    {
                        adjustedData.Dispose();
                        lease.Dispose();
                        Interlocked.Exchange(ref _colorWorkPending, 0);
                        if (staleAdjustment) QueueRender();
                    }
                }));
                if (operation.Status == DispatcherOperationStatus.Aborted)
                {
                    adjustedData.Dispose();
                    lease.Dispose();
                    Interlocked.Exchange(ref _colorWorkPending, 0);
                }
            }
            catch
            {
                adjustedData.Dispose();
                lease.Dispose();
                Interlocked.Exchange(ref _colorWorkPending, 0);
            }
        });
    }

    private void WriteFrame(Frame frame, byte[] pixels)
    {
        var format = frame.Format switch
        {
            Core.PixelFormat.Bgr32 => WpfPixelFormats.Bgr32,
            Core.PixelFormat.Bgr24 => WpfPixelFormats.Bgr24,
            Core.PixelFormat.Gray8 => WpfPixelFormats.Gray8,
            _ => WpfPixelFormats.Bgr32,
        };
        bool recreate = _bitmap is null || _bitmap.PixelWidth != frame.Width ||
                        _bitmap.PixelHeight != frame.Height || _bitmap.Format != format;
        if (recreate) _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, format, null);
        _bitmap!.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), pixels, frame.Stride, 0);
        ShownSequence = frame.Sequence;
        if (recreate) OnPropertyChanged(nameof(Source));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose() => Attach(null);
}

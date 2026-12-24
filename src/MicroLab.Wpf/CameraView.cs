using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Input;

using MicroLab.Measurement;
namespace MicroLab.Wpf;

/// <summary>Элемент для показа видео с масштабированием колесом мыши.</summary>
public sealed class CameraView : Border
{
    public static readonly DependencyProperty PresenterProperty = DependencyProperty.Register(
        nameof(Presenter), typeof(FramePresenter), typeof(CameraView),
        new PropertyMetadata(null, (d, e) => ((CameraView)d).Bind((FramePresenter?)e.NewValue)));
    public static readonly DependencyProperty ViewportRectProperty = DependencyProperty.Register(
        nameof(ViewportRect), typeof(Rect), typeof(CameraView),
        new FrameworkPropertyMetadata(new Rect(0, 0, 1, 1)));
    public static readonly DependencyProperty CalibrationMarksProperty = DependencyProperty.Register(
        nameof(CalibrationMarks), typeof(ObservableCollection<MicroLab.Core.CalibrationMark>), typeof(CameraView),
        new PropertyMetadata(null, (d, e) => ((CameraView)d).UpdateCalibrationMarks()));
    public static readonly DependencyProperty MeasurementsProperty = DependencyProperty.Register(
        nameof(Measurements), typeof(ObservableCollection<IMeasurementFigure>), typeof(CameraView));
    public static readonly DependencyProperty ActiveMeasurementToolProperty = DependencyProperty.Register(
        nameof(ActiveMeasurementTool), typeof(MeasurementToolKind), typeof(CameraView),
        new PropertyMetadata(MeasurementToolKind.None));
    public static readonly DependencyProperty MicrometersPerPixelProperty = DependencyProperty.Register(
        nameof(MicrometersPerPixel), typeof(double), typeof(CameraView));
    public static readonly DependencyProperty SelectedMeasurementIdProperty = DependencyProperty.Register(
        nameof(SelectedMeasurementId), typeof(Guid?), typeof(CameraView));
    public static readonly DependencyProperty ScaleBarVisibleProperty = DependencyProperty.Register(
        nameof(ScaleBarVisible), typeof(bool), typeof(CameraView));
    public static readonly DependencyProperty ScaleBarSelectedProperty = DependencyProperty.Register(
        nameof(ScaleBarSelected), typeof(bool), typeof(CameraView));
    public static readonly DependencyProperty ScaleBarPositionProperty = DependencyProperty.Register(
        nameof(ScaleBarPosition), typeof(Point?), typeof(CameraView));
    public static readonly DependencyProperty ShowPixelLengthProperty = DependencyProperty.Register(
        nameof(ShowPixelLength), typeof(bool), typeof(CameraView), new PropertyMetadata(true));
    public static readonly DependencyProperty SignificantDigitsProperty = DependencyProperty.Register(
        nameof(SignificantDigits), typeof(int), typeof(CameraView), new PropertyMetadata(2));
    public static readonly DependencyProperty MeasurementLineColorProperty = DependencyProperty.Register(
        nameof(MeasurementLineColor), typeof(Color), typeof(CameraView), new PropertyMetadata(Colors.Yellow));
    public static readonly DependencyProperty ScaleBarLengthMicrometersProperty = DependencyProperty.Register(
        nameof(ScaleBarLengthMicrometers), typeof(double), typeof(CameraView), new PropertyMetadata(10d));
    public static readonly DependencyProperty WhiteBalanceRoiVisibleProperty = DependencyProperty.Register(
        nameof(WhiteBalanceRoiVisible), typeof(bool), typeof(CameraView), new PropertyMetadata(false, (d, e) => ((CameraView)d).UpdateRoiVisibility()));

    private readonly ZoomImageView _zoomImage = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
    };
    private readonly Canvas _roiLayer = new() { ClipToBounds = true };
    private readonly Rectangle _roiRectangle = new()
    {
        Stroke = Brushes.Lime,
        StrokeThickness = 2,
        Fill = new SolidColorBrush(Color.FromArgb(24, 80, 255, 80)),
        IsHitTestVisible = false,
    };
    private readonly List<Ellipse> _roiHandles = [];
    private Rect _roiNormalized = new(.35, .35, .30, .30);
    private Point _dragStart;
    private int _dragHandle = -1;

    private readonly TextBlock _placeholder = new()
    {
        Text = "Нет изображения",
        Foreground = Brushes.Gray,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    public CameraView()
    {
        Background = new SolidColorBrush(Color.FromRgb(17, 17, 17));
        var grid = new Grid();
        grid.Children.Add(_zoomImage);
        grid.Children.Add(_roiLayer);
        grid.Children.Add(_placeholder);
        _roiLayer.IsHitTestVisible = false;
        _roiLayer.Children.Add(_roiRectangle);
        for (int i = 0; i < 4; i++)
        {
            var handle = new Ellipse
            {
                Width = 12, Height = 12, Fill = Brushes.White,
                Stroke = Brushes.LimeGreen, StrokeThickness = 2,
                Cursor = Cursors.SizeAll,
            };
            int handleIndex = i;
            handle.MouseLeftButtonDown += (_, e) =>
            {
                _dragHandle = handleIndex;
                _dragStart = e.GetPosition(_roiLayer);
                handle.CaptureMouse();
                e.Handled = true;
            };
            handle.MouseMove += RoiHandle_MouseMove;
            handle.MouseLeftButtonUp += (_, e) =>
            {
                _dragHandle = -1;
                handle.ReleaseMouseCapture();
                e.Handled = true;
            };
            _roiHandles.Add(handle);
            _roiLayer.Children.Add(handle);
        }
        _roiLayer.SizeChanged += (_, _) => UpdateRoiGeometry();
        UpdateRoiVisibility();
        Child = grid;
        _zoomImage.SetBinding(ZoomImageView.ViewportRectProperty,
            new Binding(nameof(ViewportRect)) { Source = this, Mode = BindingMode.TwoWay });
        _zoomImage.SetBinding(ZoomImageView.MeasurementsProperty,
            new Binding(nameof(Measurements)) { Source = this });
        _zoomImage.SetBinding(ZoomImageView.CalibrationMarksProperty,
            new Binding(nameof(CalibrationMarks)) { Source = this });
        _zoomImage.SetBinding(ZoomImageView.ActiveMeasurementToolProperty,
            new Binding(nameof(ActiveMeasurementTool)) { Source = this });
        _zoomImage.SetBinding(ZoomImageView.MicrometersPerPixelProperty,
            new Binding(nameof(MicrometersPerPixel)) { Source = this });
        _zoomImage.SetBinding(ZoomImageView.SelectedMeasurementIdProperty,
            new Binding(nameof(SelectedMeasurementId)) { Source = this, Mode = BindingMode.TwoWay });
        _zoomImage.SetBinding(ZoomImageView.ScaleBarVisibleProperty,
            new Binding(nameof(ScaleBarVisible)) { Source = this, Mode = BindingMode.TwoWay });
        _zoomImage.SetBinding(ZoomImageView.ScaleBarSelectedProperty,
            new Binding(nameof(ScaleBarSelected)) { Source = this, Mode = BindingMode.TwoWay });
        _zoomImage.SetBinding(ZoomImageView.ScaleBarPositionProperty,
            new Binding(nameof(ScaleBarPosition)) { Source = this, Mode = BindingMode.TwoWay });
        _zoomImage.SetBinding(ZoomImageView.ShowPixelLengthProperty,
            new Binding(nameof(ShowPixelLength)) { Source = this });
        _zoomImage.SetBinding(ZoomImageView.SignificantDigitsProperty,
            new Binding(nameof(SignificantDigits)) { Source = this });
        _zoomImage.SetBinding(ZoomImageView.MeasurementLineColorProperty,
            new Binding(nameof(MeasurementLineColor)) { Source = this });
        _zoomImage.SetBinding(ZoomImageView.ScaleBarLengthMicrometersProperty,
            new Binding(nameof(ScaleBarLengthMicrometers)) { Source = this });
    }

    public FramePresenter? Presenter
    {
        get => (FramePresenter?)GetValue(PresenterProperty);
        set => SetValue(PresenterProperty, value);
    }

    public Rect ViewportRect
    {
        get => (Rect)GetValue(ViewportRectProperty);
        set => SetValue(ViewportRectProperty, value);
    }

    public ObservableCollection<MicroLab.Core.CalibrationMark>? CalibrationMarks
    {
        get => (ObservableCollection<MicroLab.Core.CalibrationMark>?)GetValue(CalibrationMarksProperty);
        set => SetValue(CalibrationMarksProperty, value);
    }

    private void UpdateCalibrationMarks() => _zoomImage.InvalidateVisual();

    public ObservableCollection<IMeasurementFigure>? Measurements
    {
        get => (ObservableCollection<IMeasurementFigure>?)GetValue(MeasurementsProperty);
        set => SetValue(MeasurementsProperty, value);
    }

    public MeasurementToolKind ActiveMeasurementTool
    {
        get => (MeasurementToolKind)GetValue(ActiveMeasurementToolProperty);
        set => SetValue(ActiveMeasurementToolProperty, value);
    }

    public double MicrometersPerPixel
    {
        get => (double)GetValue(MicrometersPerPixelProperty);
        set => SetValue(MicrometersPerPixelProperty, value);
    }

    public Guid? SelectedMeasurementId
    {
        get => (Guid?)GetValue(SelectedMeasurementIdProperty);
        set => SetValue(SelectedMeasurementIdProperty, value);
    }

    public bool ScaleBarVisible
    {
        get => (bool)GetValue(ScaleBarVisibleProperty);
        set => SetValue(ScaleBarVisibleProperty, value);
    }

    public bool ScaleBarSelected
    {
        get => (bool)GetValue(ScaleBarSelectedProperty);
        set => SetValue(ScaleBarSelectedProperty, value);
    }

    public Point? ScaleBarPosition
    {
        get => (Point?)GetValue(ScaleBarPositionProperty);
        set => SetValue(ScaleBarPositionProperty, value);
    }

    public bool ShowPixelLength
    {
        get => (bool)GetValue(ShowPixelLengthProperty);
        set => SetValue(ShowPixelLengthProperty, value);
    }

    public int SignificantDigits
    {
        get => (int)GetValue(SignificantDigitsProperty);
        set => SetValue(SignificantDigitsProperty, value);
    }

    public Color MeasurementLineColor
    {
        get => (Color)GetValue(MeasurementLineColorProperty);
        set => SetValue(MeasurementLineColorProperty, value);
    }

    public double ScaleBarLengthMicrometers
    {
        get => (double)GetValue(ScaleBarLengthMicrometersProperty);
        set => SetValue(ScaleBarLengthMicrometersProperty, value);
    }

    public bool WhiteBalanceRoiVisible
    {
        get => (bool)GetValue(WhiteBalanceRoiVisibleProperty);
        set => SetValue(WhiteBalanceRoiVisibleProperty, value);
    }

    private void UpdateRoiVisibility()
    {
        _roiLayer.IsHitTestVisible = WhiteBalanceRoiVisible;
        _roiLayer.Visibility = WhiteBalanceRoiVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RoiHandle_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragHandle < 0 || sender is not Ellipse handle || !handle.IsMouseCaptured) return;
        Point current = e.GetPosition(_roiLayer);
        double dx = (current.X - _dragStart.X) / Math.Max(1, _roiLayer.ActualWidth);
        double dy = (current.Y - _dragStart.Y) / Math.Max(1, _roiLayer.ActualHeight);
        double left = _roiNormalized.Left, top = _roiNormalized.Top;
        double right = _roiNormalized.Right, bottom = _roiNormalized.Bottom;
        if (_dragHandle is 0 or 3) left = Math.Clamp(left + dx, 0, right - .05);
        if (_dragHandle is 1 or 2) right = Math.Clamp(right + dx, left + .05, 1);
        if (_dragHandle is 0 or 1) top = Math.Clamp(top + dy, 0, bottom - .05);
        if (_dragHandle is 2 or 3) bottom = Math.Clamp(bottom + dy, top + .05, 1);
        _roiNormalized = new Rect(left, top, right - left, bottom - top);
        _dragStart = current;
        UpdateRoiGeometry();
        e.Handled = true;
    }

    private void UpdateRoiGeometry()
    {
        double width = _roiLayer.ActualWidth, height = _roiLayer.ActualHeight;
        if (width <= 0 || height <= 0) return;
        double x = _roiNormalized.X * width, y = _roiNormalized.Y * height;
        double w = _roiNormalized.Width * width, h = _roiNormalized.Height * height;
        Canvas.SetLeft(_roiRectangle, x); Canvas.SetTop(_roiRectangle, y);
        _roiRectangle.Width = w; _roiRectangle.Height = h;
        Point[] positions = [new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h)];
        for (int i = 0; i < _roiHandles.Count; i++)
        {
            Canvas.SetLeft(_roiHandles[i], positions[i].X - _roiHandles[i].Width / 2);
            Canvas.SetTop(_roiHandles[i], positions[i].Y - _roiHandles[i].Height / 2);
        }
    }

    public string PlaceholderText
    {
        get => _placeholder.Text;
        set => _placeholder.Text = value;
    }

    private void Bind(FramePresenter? p)
    {
        if (p is null)
        {
            BindingOperations.ClearBinding(_zoomImage, ZoomImageView.SourceProperty);
            BindingOperations.ClearBinding(_placeholder, VisibilityProperty);
            return;
        }

        _zoomImage.SetBinding(ZoomImageView.SourceProperty,
            new Binding(nameof(FramePresenter.Source)) { Source = p });
        _placeholder.SetBinding(VisibilityProperty, new Binding(nameof(FramePresenter.Source))
        {
            Source = p,
            Converter = NullToVisible.Instance,
        });
    }

    private sealed class NullToVisible : IValueConverter
    {
        public static readonly NullToVisible Instance = new();
        public object Convert(object? value, Type t, object? p, System.Globalization.CultureInfo c) =>
            value is null ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object? value, Type t, object? p, System.Globalization.CultureInfo c) => throw new NotSupportedException();
    }
}

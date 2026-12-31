using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DICE.DisplacementMeasurement;
using Point = System.Windows.Point;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;

namespace DICE.CameraAlignment;

// Image, recognition rectangles, selection and crosshairs are siblings in one
// source-pixel Canvas. Only that Canvas is transformed; the viewport clips it.
public sealed class CameraPixelViewport : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(BitmapSource),
        typeof(CameraPixelViewport), new PropertyMetadata(null, (d, _) => ((CameraPixelViewport)d).UpdateImage()));
    public static readonly DependencyProperty MatchesProperty = DependencyProperty.Register(nameof(Matches), typeof(IReadOnlyList<ShapeResult>),
        typeof(CameraPixelViewport), new PropertyMetadata(null, Redraw));
    public static readonly DependencyProperty ShowCameraCrosshairProperty = DependencyProperty.Register(nameof(ShowCameraCrosshair), typeof(bool),
        typeof(CameraPixelViewport), new PropertyMetadata(false, Redraw));
    public static readonly DependencyProperty ShowTargetCrosshairProperty = DependencyProperty.Register(nameof(ShowTargetCrosshair), typeof(bool),
        typeof(CameraPixelViewport), new PropertyMetadata(false, Redraw));
    public static readonly DependencyProperty SelectionProperty = DependencyProperty.Register(nameof(Selection), typeof(Int32Rect?),
        typeof(CameraPixelViewport), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, Redraw));
    public static readonly DependencyProperty IsSelectingProperty = DependencyProperty.Register(nameof(IsSelecting), typeof(bool),
        typeof(CameraPixelViewport), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, Redraw));

    public BitmapSource? Source { get => (BitmapSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public IReadOnlyList<ShapeResult>? Matches { get => (IReadOnlyList<ShapeResult>?)GetValue(MatchesProperty); set => SetValue(MatchesProperty, value); }
    public bool ShowCameraCrosshair { get => (bool)GetValue(ShowCameraCrosshairProperty); set => SetValue(ShowCameraCrosshairProperty, value); }
    public bool ShowTargetCrosshair { get => (bool)GetValue(ShowTargetCrosshairProperty); set => SetValue(ShowTargetCrosshairProperty, value); }
    public Int32Rect? Selection { get => (Int32Rect?)GetValue(SelectionProperty); set => SetValue(SelectionProperty, value); }
    public bool IsSelecting { get => (bool)GetValue(IsSelectingProperty); set => SetValue(IsSelectingProperty, value); }

    private readonly Grid _viewport = new() { Background = Brushes.Transparent, ClipToBounds = true, Focusable = true };
    private readonly Canvas _host = new();
    private readonly Canvas _sourceCanvas = new() { ClipToBounds = true };
    private readonly System.Windows.Controls.Image _image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _translation = new();
    private EditableImageRectangle? _editor;
    private Point? _panOrigin;
    private Vector _panStart;
    private MouseButton _panButton;
    private bool _adjusted;

    public CameraPixelViewport()
    {
        var root = new Grid { Background = Brushes.Black, ClipToBounds = true };
        root.Children.Add(_viewport);
        _viewport.Children.Add(_host);
        _host.Children.Add(_sourceCanvas);
        _sourceCanvas.Children.Add(_image);
        _sourceCanvas.Children.Add(_overlay);
        _sourceCanvas.RenderTransform = new TransformGroup { Children = { _scale, _translation } };
        var toolbar = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8) };
        var fit = new System.Windows.Controls.Button { Content = "适应窗口", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(2) };
        var actual = new System.Windows.Controls.Button { Content = "原始尺寸 1:1", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(2) };
        fit.Click += (_, _) => FitToWindow();
        actual.Click += (_, _) => ActualSize();
        toolbar.Children.Add(actual);
        toolbar.Children.Add(fit);
        root.Children.Add(toolbar);
        Content = root;
        _viewport.SizeChanged += (_, _) => { if (!_adjusted) FitToWindow(); };
        _viewport.PreviewMouseWheel += OnWheel;
        _viewport.PreviewMouseDown += OnMouseDown;
        _viewport.PreviewMouseMove += OnMouseMove;
        _viewport.PreviewMouseUp += OnMouseUp;
        _viewport.LostMouseCapture += (_, _) => CancelInteraction();
        _viewport.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            CancelInteraction();
            SetCurrentValue(IsSelectingProperty, false);
            if (_viewport.IsMouseCaptured) _viewport.ReleaseMouseCapture();
            e.Handled = true;
        };
    }

    public Point SourceToViewport(Point point) => _sourceCanvas.RenderTransform.Transform(point);
    public Point ViewportToSource(Point point) => _sourceCanvas.RenderTransform.Inverse?.Transform(point) ?? point;

    private static void Redraw(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((CameraPixelViewport)d).DrawOverlay();

    private void UpdateImage()
    {
        _image.Source = Source;
        if (Source is not BitmapSource image)
        {
            _overlay.Children.Clear();
            return;
        }
        if (_sourceCanvas.Width == image.PixelWidth && _sourceCanvas.Height == image.PixelHeight) return;
        _sourceCanvas.Width = _image.Width = _overlay.Width = image.PixelWidth;
        _sourceCanvas.Height = _image.Height = _overlay.Height = image.PixelHeight;
        CancelInteraction();
        FitToWindow();
    }

    public void FitToWindow()
    {
        if (Source is null || _viewport.ActualWidth <= 0 || _viewport.ActualHeight <= 0) return;
        double scale = Math.Min(_viewport.ActualWidth / Source.PixelWidth, _viewport.ActualHeight / Source.PixelHeight);
        _scale.ScaleX = _scale.ScaleY = scale;
        _translation.X = (_viewport.ActualWidth - Source.PixelWidth * scale) / 2;
        _translation.Y = (_viewport.ActualHeight - Source.PixelHeight * scale) / 2;
        _adjusted = false;
        DrawOverlay();
    }

    public void ActualSize()
    {
        if (Source is null) return;
        double scale = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
        _scale.ScaleX = _scale.ScaleY = scale;
        _translation.X = (_viewport.ActualWidth - Source.PixelWidth * scale) / 2;
        _translation.Y = (_viewport.ActualHeight - Source.PixelHeight * scale) / 2;
        _adjusted = true;
        DrawOverlay();
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Source is null || _editor is not null || _panOrigin is not null) return;
        ZoomAt(e.GetPosition(_viewport), e.Delta);
        e.Handled = true;
    }

    private void ZoomAt(Point pointer, int delta)
    {
        Point pixel = ViewportToSource(pointer);
        double scale = Math.Clamp(_scale.ScaleX * (delta > 0 ? 1.2 : 1 / 1.2), 0.01, 64);
        _scale.ScaleX = _scale.ScaleY = scale;
        _translation.X = pointer.X - pixel.X * scale;
        _translation.Y = pointer.Y - pixel.Y * scale;
        _adjusted = true;
        DrawOverlay();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Source is null || _panOrigin is not null || _editor is not null) return;
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle or MouseButton.Right)) return;
        _viewport.Focus();
        Point pointer = e.GetPosition(_viewport);
        Point pixel = ViewportToSource(pointer);
        var hit = e.ChangedButton == MouseButton.Left && !IsSelecting && Selection is Int32Rect selected
            ? EditableImageRectangle.HitTest(new Rect(selected.X, selected.Y, selected.Width, selected.Height), pixel, 6 / _scale.ScaleX)
            : null;
        if (e.ChangedButton == MouseButton.Left && (IsSelecting || hit is not null))
        {
            if (pixel.X < 0 || pixel.Y < 0 || pixel.X > Source.PixelWidth || pixel.Y > Source.PixelHeight) return;
            Rect original = Selection is Int32Rect roi ? new Rect(roi.X, roi.Y, roi.Width, roi.Height) : Rect.Empty;
            _editor = new EditableImageRectangle(original, pixel, hit ?? EditableImageRectangle.Handle.Create, Source.PixelWidth, Source.PixelHeight);
        }
        else
        {
            _panOrigin = pointer;
            _panStart = new Vector(_translation.X, _translation.Y);
            _panButton = e.ChangedButton;
            _adjusted = true;
        }
        if (!_viewport.CaptureMouse()) CancelInteraction();
        DrawOverlay();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        Point pointer = e.GetPosition(_viewport);
        if (_panOrigin is Point origin)
        {
            _translation.X = _panStart.X + pointer.X - origin.X;
            _translation.Y = _panStart.Y + pointer.Y - origin.Y;
            _viewport.Cursor = Cursors.SizeAll;
            return;
        }
        if (_editor is not null)
        {
            _editor.Update(ViewportToSource(pointer));
            DrawOverlay();
            return;
        }
        var hit = Selection is Int32Rect roi ? EditableImageRectangle.HitTest(new Rect(roi.X, roi.Y, roi.Width, roi.Height),
            ViewportToSource(pointer), 6 / _scale.ScaleX) : null;
        _viewport.Cursor = IsSelecting ? Cursors.Cross : hit is not null ? EditableImageRectangle.CursorFor(hit.Value) : Cursors.Arrow;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_editor is not null && e.ChangedButton == MouseButton.Left)
        {
            _editor.Update(ViewportToSource(e.GetPosition(_viewport)));
            Int32Rect selection = _editor.ToPixelRectangle();
            _editor = null;
            SetCurrentValue(IsSelectingProperty, false);
            SetCurrentValue(SelectionProperty, selection);
        }
        else if (_panOrigin is null || _panButton != e.ChangedButton) return;
        CancelInteraction();
        if (_viewport.IsMouseCaptured) _viewport.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void CancelInteraction()
    {
        _editor = null;
        _panOrigin = null;
        _viewport.Cursor = Cursors.Arrow;
        DrawOverlay();
    }

    private void DrawOverlay()
    {
        _overlay.Children.Clear();
        if (Source is null) return;
        double thickness = 1.5 / _scale.ScaleX;
        if (Matches is not null)
            foreach (ShapeResult result in Matches)
                AddRectangle(new Rect(result.X, result.Y, result.Width, result.Height), Brushes.Lime, thickness);
        Rect? selection = _editor?.Preview ?? (Selection is Int32Rect roi ? new Rect(roi.X, roi.Y, roi.Width, roi.Height) : null);
        if (selection is Rect rectangle)
        {
            AddRectangle(rectangle, Brushes.DeepSkyBlue, thickness, _editor is not null);
            double size = 6 / _scale.ScaleX;
            foreach (Point point in new[] { rectangle.TopLeft, rectangle.TopRight, rectangle.BottomLeft, rectangle.BottomRight,
                new Point(rectangle.Left + rectangle.Width / 2, rectangle.Top), new Point(rectangle.Left + rectangle.Width / 2, rectangle.Bottom),
                new Point(rectangle.Left, rectangle.Top + rectangle.Height / 2), new Point(rectangle.Right, rectangle.Top + rectangle.Height / 2) })
            {
                var handle = new System.Windows.Shapes.Rectangle { Width = size, Height = size, Fill = Brushes.DeepSkyBlue };
                Canvas.SetLeft(handle, point.X - size / 2); Canvas.SetTop(handle, point.Y - size / 2);
                _overlay.Children.Add(handle);
            }
        }
        if (ShowCameraCrosshair) AddCrosshair(Source.PixelWidth / 2.0, Source.PixelHeight / 2.0, Brushes.Cyan, "CameraCrosshair");
        if (ShowTargetCrosshair && Matches?.Count == 1)
        {
            ShapeResult result = Matches[0];
            AddCrosshair(result.X + result.Width / 2.0, result.Y + result.Height / 2.0, Brushes.OrangeRed, "TargetCrosshair");
        }
    }

    private void AddRectangle(Rect rect, System.Windows.Media.Brush brush, double thickness, bool preview = false)
    {
        if (rect.IsEmpty) return;
        var shape = new System.Windows.Shapes.Rectangle { Width = rect.Width, Height = rect.Height,
            Stroke = brush, StrokeThickness = thickness, StrokeDashArray = preview ? new DoubleCollection { 5, 3 } : null };
        Canvas.SetLeft(shape, rect.X); Canvas.SetTop(shape, rect.Y);
        _overlay.Children.Add(shape);
    }

    private void AddCrosshair(double x, double y, System.Windows.Media.Brush brush, string tag)
    {
        double arm = 18 / _scale.ScaleX;
        _overlay.Children.Add(new Line { X1 = x - arm, X2 = x + arm, Y1 = y, Y2 = y,
            Stroke = brush, StrokeThickness = 1.5 / _scale.ScaleX, Tag = tag });
        _overlay.Children.Add(new Line { X1 = x, X2 = x, Y1 = y - arm, Y2 = y + arm,
            Stroke = brush, StrokeThickness = 1.5 / _scale.ScaleX, Tag = tag });
    }
}

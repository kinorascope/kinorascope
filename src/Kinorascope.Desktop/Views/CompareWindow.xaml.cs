using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Kinorascope.Desktop.ViewModels;

namespace Kinorascope.Desktop.Views;

/// <summary>
/// Compare window: one view — a zoom and the image point at the centre — shared by every surface, so the side by
/// side pictures always show the same place at the same size. The mouse wheel zooms at the pointer, dragging moves the picture (in
/// Wipe the left button moves the divider and the right or middle button moves the picture), a double-click fits; side by side, the
/// pointer of one picture is marked at the same place of the other. Opened only by the user's click.
/// </summary>
public partial class CompareWindow
{
    private const double WheelStep = 1.25;
    private const double MaxZoom = 32;

    private readonly CompareViewModel _model;
    private double _scale = 1;
    private Point _center;
    private bool _hasView;
    private bool _settingZoom;
    private FrameworkElement? _dragSurface;
    private Point _dragLast;

    /// <summary>Initializes a new instance of the <see cref="CompareWindow"/> class.</summary>
    /// <param name="model">The view model.</param>
    public CompareWindow(CompareViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        DataContext = model;
        InitializeComponent();
        model.PropertyChanged += OnModelChanged;
        Loaded += async (_, _) => await model.InitializeAsync().ConfigureAwait(true);
        Closed += (_, _) => model.PropertyChanged -= OnModelChanged;
    }

    /// <summary>Gets the screen pixels per device-independent pixel (1:1 means one image pixel per screen pixel).</summary>
    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>Gets the surface that defines the view in the current mode.</summary>
    private FrameworkElement ActiveSurface => _model.Mode == CompareMode.SideBySide ? LeftSurface : Surface;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CompareViewModel.Zoom) when !_settingZoom:
                ApplyPreset();
                break;
            case nameof(CompareViewModel.ImageWidth):
            case nameof(CompareViewModel.ImageHeight):
                if (!_hasView || _model.Zoom == CompareZoom.Fit)
                {
                    ApplyPreset();
                }
                else
                {
                    ApplyView();
                }

                break;
            case nameof(CompareViewModel.Mode):
                // The other mode has a surface of another size: the same place stays in the middle, Fit fits again.
                Dispatcher.InvokeAsync(() =>
                {
                    if (_model.Zoom == CompareZoom.Fit)
                    {
                        ApplyPreset();
                    }
                    else
                    {
                        ApplyView();
                    }
                }, System.Windows.Threading.DispatcherPriority.Loaded);
                break;
        }
    }

    private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_model.Zoom == CompareZoom.Fit)
        {
            ApplyPreset();
        }
        else
        {
            ApplyView();
        }
    }

    /// <summary>Applies the zoom chosen in the list (Fit, 100 %, 200 %, 400 %); a custom zoom keeps the current view.</summary>
    private void ApplyPreset()
    {
        if (_model.ImageWidth <= 0 || _model.ImageHeight <= 0)
        {
            return;
        }

        var surface = ActiveSurface;
        if (_model.Zoom == CompareZoom.Fit || !_hasView)
        {
            _center = new Point(_model.ImageWidth / 2, _model.ImageHeight / 2);
        }

        _scale = _model.Zoom switch
        {
            CompareZoom.Fit => FitScale(surface),
            CompareZoom.Free => _hasView ? _scale : FitScale(surface),
            _ => _model.ZoomFactor / DpiScale,
        };
        _hasView = true;
        ApplyView();
    }

    private double FitScale(FrameworkElement surface)
    {
        var width = Math.Max(1, surface.ActualWidth);
        var height = Math.Max(1, surface.ActualHeight);
        return Math.Min(width / _model.ImageWidth, height / _model.ImageHeight);
    }

    /// <summary>Applies the shared view to every surface (both pictures side by side get the same transform).</summary>
    private void ApplyView()
    {
        if (!_hasView || _model.ImageWidth <= 0)
        {
            return;
        }

        ClampCenter(ActiveSurface);
        Place(Surface, SurfaceScale, SurfaceShift);
        Place(LeftSurface, LeftScale, LeftShift);
        Place(RightSurface, RightScale, RightShift);

        // Sharp pixels from 1:1 up, smooth when shrunk; the divider keeps its width on the screen.
        var mode = _scale * DpiScale >= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality;
        foreach (var image in new[] { OverlayReference, OverlayEncoded, OverlayDifference, LeftImage, RightImage })
        {
            RenderOptions.SetBitmapScalingMode(image, mode);
        }

        Divider.StrokeThickness = 2 / _scale;
        _model.ZoomPercent = _scale * DpiScale * 100;
    }

    private void Place(FrameworkElement surface, ScaleTransform scale, TranslateTransform shift)
    {
        scale.ScaleX = _scale;
        scale.ScaleY = _scale;
        shift.X = Math.Round((surface.ActualWidth / 2) - (_center.X * _scale));
        shift.Y = Math.Round((surface.ActualHeight / 2) - (_center.Y * _scale));
    }

    /// <summary>Keeps the picture in the surface: centred while it is smaller, its edges never inside the surface when larger.</summary>
    private void ClampCenter(FrameworkElement surface)
    {
        _center = new Point(Clamp(_center.X, _model.ImageWidth, surface.ActualWidth), Clamp(_center.Y, _model.ImageHeight, surface.ActualHeight));

        double Clamp(double value, double imageSize, double viewSize)
        {
            var half = viewSize / 2 / _scale;
            return imageSize * _scale <= viewSize ? imageSize / 2 : Math.Clamp(value, half, imageSize - half);
        }
    }

    private void OnSurfaceWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not FrameworkElement surface || _model.ImageWidth <= 0 || !_hasView)
        {
            return;
        }

        // The image point under the pointer stays under the pointer.
        var pointer = e.GetPosition(surface);
        var under = ImagePoint(surface, pointer);
        var minimum = Math.Min(FitScale(surface), 1 / DpiScale) / 2;
        _scale = Math.Clamp(_scale * Math.Pow(WheelStep, e.Delta / 120.0), minimum, MaxZoom);
        _center = new Point(under.X - ((pointer.X - (surface.ActualWidth / 2)) / _scale), under.Y - ((pointer.Y - (surface.ActualHeight / 2)) / _scale));
        SetZoom(CompareZoom.Free);
        ApplyView();
        ShowPointer(surface, pointer);
        e.Handled = true;
    }

    private void OnSurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement surface)
        {
            return;
        }

        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            SetZoom(CompareZoom.Fit);
            ApplyPreset();
            e.Handled = true;
            return;
        }

        if (e.ChangedButton == MouseButton.Left && _model.Mode == CompareMode.Wipe)
        {
            MoveDivider(e);
            surface.CaptureMouse();
            e.Handled = true;
            return;
        }

        _dragSurface = surface;
        _dragLast = e.GetPosition(surface);
        surface.CaptureMouse();
        e.Handled = true;
    }

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement surface)
        {
            return;
        }

        var pointer = e.GetPosition(surface);
        if (_dragSurface is not null && ReferenceEquals(_dragSurface, surface))
        {
            _center = new Point(_center.X - ((pointer.X - _dragLast.X) / _scale), _center.Y - ((pointer.Y - _dragLast.Y) / _scale));
            _dragLast = pointer;
            ApplyView();
        }
        else if (e.LeftButton == MouseButtonState.Pressed && _model.Mode == CompareMode.Wipe && surface.IsMouseCaptured)
        {
            MoveDivider(e);
        }

        ShowPointer(surface, pointer);
    }

    private void OnSurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement surface && surface.IsMouseCaptured)
        {
            surface.ReleaseMouseCapture();
        }

        _dragSurface = null;
    }

    private void OnSurfaceLostCapture(object sender, MouseEventArgs e) => _dragSurface = null;

    private void OnSurfaceMouseLeave(object sender, MouseEventArgs e)
    {
        LeftMark.Visibility = Visibility.Collapsed;
        RightMark.Visibility = Visibility.Collapsed;
    }

    /// <summary>Side by side: marks the pointer's place in the other picture (both have the same transform and size).</summary>
    private void ShowPointer(FrameworkElement surface, Point pointer)
    {
        if (_model.Mode != CompareMode.SideBySide)
        {
            return;
        }

        var (mark, other) = ReferenceEquals(surface, LeftSurface) ? (RightMark, LeftMark) : (LeftMark, RightMark);
        other.Visibility = Visibility.Collapsed;
        mark.Visibility = Visibility.Visible;
        Canvas.SetLeft(mark, pointer.X);
        Canvas.SetTop(mark, pointer.Y);
    }

    private Point ImagePoint(FrameworkElement surface, Point pointer) =>
        new(_center.X + ((pointer.X - (surface.ActualWidth / 2)) / _scale), _center.Y + ((pointer.Y - (surface.ActualHeight / 2)) / _scale));

    private void SetZoom(CompareZoom zoom)
    {
        _settingZoom = true;
        try
        {
            _model.Zoom = zoom;
        }
        finally
        {
            _settingZoom = false;
        }
    }

    private void MoveDivider(MouseEventArgs e)
    {
        if (_model.ImageWidth <= 0)
        {
            return;
        }

        var x = e.GetPosition(ImageHost).X;
        _model.WipePosition = Math.Clamp(x / _model.ImageWidth, 0, 1);
    }

    private void OnGraphClick(object sender, MouseButtonEventArgs e) => _model.JumpToGraph(e.GetPosition((IInputElement)sender).X);
}

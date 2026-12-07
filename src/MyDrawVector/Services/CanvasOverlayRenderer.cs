using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using Windows.Foundation;
using Windows.UI;

namespace MyDrawVector.Services;

public sealed class CanvasOverlayRenderer
{
    private readonly SolidColorBrush _selectionBrush = new(Colors.DodgerBlue);
    private readonly SolidColorBrush _groupItemBrush = new(Color.FromArgb(150, 0, 120, 215));
    private readonly SolidColorBrush _whiteBrush = new(Colors.White);
    private readonly SolidColorBrush _snapStrokeBrush = new(Color.FromArgb(255, 240, 128, 0));
    private readonly SolidColorBrush _snapFillBrush = new(Color.FromArgb(48, 240, 128, 0));

    private readonly Canvas _poolCanvas;
    private readonly Polygon _singleOutline;
    private readonly Rectangle _groupOutline;
    private readonly List<Polygon> _groupItemOutlines = [];
    private readonly Rectangle[] _resizeHandles = new Rectangle[8];
    private readonly Line _rotationLine;
    private readonly Ellipse _rotationHandle;
    private readonly Ellipse _snapRing;
    private readonly Ellipse _snapDot;

    public CanvasOverlayRenderer()
    {
        _poolCanvas = new Canvas { IsHitTestVisible = false };

        _singleOutline = new Polygon
        {
            Stroke = _selectionBrush,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = null,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        for (var i = 0; i < 4; i++)
        {
            _singleOutline.Points.Add(default);
        }

        _groupOutline = new Rectangle
        {
            Stroke = _selectionBrush,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = null,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _rotationLine = new Line
        {
            Stroke = _selectionBrush,
            StrokeThickness = 1.5,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _rotationHandle = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = _whiteBrush,
            Stroke = _selectionBrush,
            StrokeThickness = 2,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _snapRing = new Ellipse
        {
            Width = 16,
            Height = 16,
            Fill = _snapFillBrush,
            Stroke = _snapStrokeBrush,
            StrokeThickness = 2,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _snapDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = _snapStrokeBrush,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        _poolCanvas.Children.Add(_singleOutline);
        _poolCanvas.Children.Add(_groupOutline);
        _poolCanvas.Children.Add(_rotationLine);
        _poolCanvas.Children.Add(_rotationHandle);

        for (var i = 0; i < _resizeHandles.Length; i++)
        {
            var handle = new Rectangle
            {
                Width = 9,
                Height = 9,
                RadiusX = 1,
                RadiusY = 1,
                Fill = _whiteBrush,
                Stroke = _selectionBrush,
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            _resizeHandles[i] = handle;
            _poolCanvas.Children.Add(handle);
        }

        _poolCanvas.Children.Add(_snapRing);
        _poolCanvas.Children.Add(_snapDot);
    }

    public void Hide(Canvas host)
    {
        if (host.Children.Count == 1 && ReferenceEquals(host.Children[0], _poolCanvas))
        {
            _poolCanvas.Visibility = Visibility.Collapsed;
            return;
        }

        host.Children.Clear();
    }

    public void RenderSingleSelection(
        Canvas host,
        SceneObject selected,
        Func<PointD, Point> worldToScreen,
        Point[] handles,
        (Point Anchor, Point Handle)? rotation,
        int hoveredHandleIndex,
        PointD? snapPreview)
    {
        EnsureAttached(host);
        _groupOutline.Visibility = Visibility.Collapsed;
        HideGroupItemOutlines(0);

        var corners = selected.Transform.GetWorldCorners();
        for (var i = 0; i < 4; i++)
        {
            _singleOutline.Points[i] = worldToScreen(corners[i]);
        }

        _singleOutline.Visibility = Visibility.Visible;
        UpdateHandles(handles, hoveredHandleIndex);
        UpdateRotation(rotation, hoveredHandleIndex == 8);
        UpdateSnapPreview(snapPreview, worldToScreen);
    }

    public void RenderMultiSelection(
        Canvas host,
        IReadOnlyList<SceneObject> selection,
        RectD bounds,
        Func<PointD, Point> worldToScreen,
        Point[] handles,
        (Point Anchor, Point Handle) rotation,
        int hoveredHandleIndex,
        PointD? snapPreview,
        bool showMemberOutlines = true)
    {
        EnsureAttached(host);
        _singleOutline.Visibility = Visibility.Collapsed;

        if (showMemberOutlines)
        {
            for (var i = 0; i < selection.Count; i++)
            {
                var outline = GetOrCreateGroupItemOutline(i);
                var corners = selection[i].Transform.GetWorldCorners();
                for (var c = 0; c < 4; c++)
                {
                    outline.Points[c] = worldToScreen(corners[c]);
                }

                outline.Visibility = Visibility.Visible;
            }

            HideGroupItemOutlines(selection.Count);
        }
        else
        {
            HideGroupItemOutlines(0);
        }

        var topLeft = worldToScreen(new PointD(bounds.X, bounds.Y));
        var bottomRight = worldToScreen(new PointD(bounds.Right, bounds.Bottom));
        _groupOutline.Width = Math.Max(1, bottomRight.X - topLeft.X);
        _groupOutline.Height = Math.Max(1, bottomRight.Y - topLeft.Y);
        Canvas.SetLeft(_groupOutline, topLeft.X);
        Canvas.SetTop(_groupOutline, topLeft.Y);
        _groupOutline.Visibility = Visibility.Visible;

        UpdateHandles(handles, hoveredHandleIndex);
        UpdateRotation(rotation, hoveredHandleIndex == 8);
        UpdateSnapPreview(snapPreview, worldToScreen);
    }

    private void EnsureAttached(Canvas host)
    {
        if (host.Children.Count != 1 || !ReferenceEquals(host.Children[0], _poolCanvas))
        {
            host.Children.Clear();
            host.Children.Add(_poolCanvas);
        }

        _poolCanvas.Visibility = Visibility.Visible;
    }

    private Polygon GetOrCreateGroupItemOutline(int index)
    {
        while (_groupItemOutlines.Count <= index)
        {
            var outline = new Polygon
            {
                Stroke = _groupItemBrush,
                StrokeThickness = 1,
                Fill = null,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            for (var i = 0; i < 4; i++)
            {
                outline.Points.Add(default);
            }

            _groupItemOutlines.Add(outline);
            _poolCanvas.Children.Insert(0, outline);
        }

        return _groupItemOutlines[index];
    }

    private void HideGroupItemOutlines(int startIndex)
    {
        for (var i = startIndex; i < _groupItemOutlines.Count; i++)
        {
            _groupItemOutlines[i].Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateHandles(Point[] handles, int hoveredHandleIndex)
    {
        var count = Math.Min(handles.Length, _resizeHandles.Length);
        for (var i = 0; i < count; i++)
        {
            var rect = _resizeHandles[i];
            rect.Fill = i == hoveredHandleIndex ? _selectionBrush : _whiteBrush;
            Canvas.SetLeft(rect, handles[i].X - 4.5);
            Canvas.SetTop(rect, handles[i].Y - 4.5);
            rect.Visibility = Visibility.Visible;
        }

        for (var i = count; i < _resizeHandles.Length; i++)
        {
            _resizeHandles[i].Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateRotation((Point Anchor, Point Handle)? rotation, bool isHovered)
    {
        if (rotation is null)
        {
            _rotationLine.Visibility = Visibility.Collapsed;
            _rotationHandle.Visibility = Visibility.Collapsed;
            return;
        }

        var (anchor, handle) = rotation.Value;
        _rotationLine.X1 = anchor.X;
        _rotationLine.Y1 = anchor.Y;
        _rotationLine.X2 = handle.X;
        _rotationLine.Y2 = handle.Y;
        _rotationLine.Visibility = Visibility.Visible;

        _rotationHandle.Fill = isHovered ? _selectionBrush : _whiteBrush;
        Canvas.SetLeft(_rotationHandle, handle.X - 7);
        Canvas.SetTop(_rotationHandle, handle.Y - 7);
        _rotationHandle.Visibility = Visibility.Visible;
    }

    private void UpdateSnapPreview(PointD? snapPreview, Func<PointD, Point> worldToScreen)
    {
        if (snapPreview is not PointD world)
        {
            _snapRing.Visibility = Visibility.Collapsed;
            _snapDot.Visibility = Visibility.Collapsed;
            return;
        }

        var screen = worldToScreen(world);
        Canvas.SetLeft(_snapRing, screen.X - 8);
        Canvas.SetTop(_snapRing, screen.Y - 8);
        _snapRing.Visibility = Visibility.Visible;

        Canvas.SetLeft(_snapDot, screen.X - 3);
        Canvas.SetTop(_snapDot, screen.Y - 3);
        _snapDot.Visibility = Visibility.Visible;
    }
}

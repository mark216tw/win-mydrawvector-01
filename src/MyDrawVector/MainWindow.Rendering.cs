using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.ApplicationModel.Resources;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using MyDrawVector.Core.Editing;
using MyDrawVector.Core.Export;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using MyDrawVector.Core.Serialization;
using MyDrawVector.Controls;
using MyDrawVector.Helpers;
using MyDrawVector.Services;
using MyDrawVector.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using PlatformFileOpenPicker = Microsoft.Windows.Storage.Pickers.FileOpenPicker;
using PlatformFileSavePicker = Microsoft.Windows.Storage.Pickers.FileSavePicker;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;
using IOPath = System.IO.Path;
using PointD = MyDrawVector.Core.Models.PointD;
using ColorHelper = MyDrawVector.Helpers.ColorHelper;

namespace MyDrawVector;


public sealed partial class MainWindow
{
    // ---------------------------------------------------------------- rendering

    private readonly record struct VisualRenderState(int ContentHash, int TransformHash, bool IsVisible, int ZIndex);

    private readonly Dictionary<string, VisualRenderState> _visualStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Layer> _layersByIdScratch = new(StringComparer.Ordinal);
    private readonly HashSet<string> _liveIdsScratch = new(StringComparer.Ordinal);
    private readonly List<string> _staleIdsScratch = [];

    private void RenderAll()
    {
        if (!_isLoaded)
        {
            return;
        }

        var document = _viewModel.Document;
        UpdatePage(document);
        _layersByIdScratch.Clear();
        foreach (var layer in document.Layers)
        {
            _layersByIdScratch[layer.Id] = layer;
        }

        _liveIdsScratch.Clear();
        var visualIndex = 0;
        foreach (var item in document.OrderedObjects())
        {
            _liveIdsScratch.Add(item.Id);
            var visual = GetOrCreateVisual(item);
            var layerVisible = !_layersByIdScratch.TryGetValue(item.LayerId, out var layer) || layer.IsVisible;
            var effectiveVisible = item.IsVisible && layerVisible;
            var contentHash = ComputeContentHash(item);
            var transformHash = ComputeTransformHash(item.Transform);
            var zIndex = visualIndex++;

            var hasState = _visualStates.TryGetValue(item.Id, out var prev);
            if (!hasState || prev.ContentHash != contentHash)
            {
                UpdateVisual(visual, item);
            }
            else if (prev.TransformHash != transformHash)
            {
                UpdateVisualTransform(visual, item);
            }

            if (!hasState || prev.IsVisible != effectiveVisible)
            {
                visual.Visibility = effectiveVisible ? Visibility.Visible : Visibility.Collapsed;
            }

            if (!hasState || prev.ZIndex != zIndex)
            {
                Canvas.SetZIndex(visual, zIndex);
            }

            _visualStates[item.Id] = new VisualRenderState(contentHash, transformHash, effectiveVisible, zIndex);
        }

        if (_visuals.Count > _liveIdsScratch.Count)
        {
            _staleIdsScratch.Clear();
            foreach (var id in _visuals.Keys)
            {
                if (!_liveIdsScratch.Contains(id))
                {
                    _staleIdsScratch.Add(id);
                }
            }

            foreach (var id in _staleIdsScratch)
            {
                ObjectCanvas.Children.Remove(_visuals[id]);
                _visuals.Remove(id);
                _visualStates.Remove(id);
            }
        }

        CanvasHint.Visibility = document.Objects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderOverlay();
        UpdateInspector();
        UpdateChrome();
    }

    private static int ComputeTransformHash(ObjectTransform t)
    {
        return HashCode.Combine(t.CenterX, t.CenterY, t.Width, t.Height, t.Rotation, t.FlipH, t.FlipV);
    }

    private int ComputeContentHash(SceneObject item)
    {
        var hash = new HashCode();
        hash.Add(item.Opacity);
        hash.Add(item.Transform.Width);
        hash.Add(item.Transform.Height);

        switch (item)
        {
            case ShapeObject shape:
                hash.Add(shape.Kind);
                hash.Add(shape.Fill, StringComparer.OrdinalIgnoreCase);
                hash.Add(shape.IsFilled);
                hash.Add(shape.Stroke, StringComparer.OrdinalIgnoreCase);
                hash.Add(shape.IsStroked);
                hash.Add(shape.StrokeWidth);
                hash.Add(shape.Dash, StringComparer.Ordinal);
                hash.Add(shape.CornerRadius);
                break;
            case TextObject text:
                hash.Add(text.Text, StringComparer.Ordinal);
                hash.Add(text.FontFamily, StringComparer.Ordinal);
                hash.Add(text.FontSize);
                hash.Add(text.FontWeight);
                hash.Add(text.Bold);
                hash.Add(text.Italic);
                hash.Add(text.Underline);
                hash.Add(text.Color, StringComparer.OrdinalIgnoreCase);
                hash.Add(text.Align);
                hash.Add(text.LineSpacing);
                break;
            case ImageObject image:
                hash.Add(image.AssetId, StringComparer.Ordinal);
                var bitmap = _assets.Find(image.AssetId)?.Bitmap;
                hash.Add(bitmap is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(bitmap));
                break;
            case PathObject freehand:
                hash.Add(freehand.Stroke, StringComparer.OrdinalIgnoreCase);
                hash.Add(freehand.StrokeWidth);
                hash.Add(freehand.Dash, StringComparer.Ordinal);
                hash.Add(freehand.Points.Count);
                foreach (var pt in freehand.Points)
                {
                    hash.Add(pt.X);
                    hash.Add(pt.Y);
                }

                break;
            case PolygonObject polygon:
                hash.Add(polygon.Fill, StringComparer.OrdinalIgnoreCase);
                hash.Add(polygon.IsFilled);
                hash.Add(polygon.Stroke, StringComparer.OrdinalIgnoreCase);
                hash.Add(polygon.IsStroked);
                hash.Add(polygon.StrokeWidth);
                hash.Add(polygon.Dash, StringComparer.Ordinal);
                hash.Add(polygon.Smoothness);
                hash.Add(polygon.Vertices.Count);
                foreach (var vertex in polygon.Vertices)
                {
                    hash.Add(vertex.X);
                    hash.Add(vertex.Y);
                    hash.Add(vertex.IsSmooth);
                }

                break;
        }

        return hash.ToHashCode();
    }

    private readonly Dictionary<string, FontFamily> _fontFamilies = new(StringComparer.Ordinal);
    private double _pageWidth = -1;
    private double _pageHeight = -1;
    private string? _pageBackground;

    private void UpdatePage(Document document)
    {
        var width = Math.Max(1, document.Canvas.Width);
        var height = Math.Max(1, document.Canvas.Height);
        var sizeChanged = Math.Abs(_pageWidth - width) > 0.5 || Math.Abs(_pageHeight - height) > 0.5;
        if (sizeChanged)
        {
            _pageWidth = width;
            _pageHeight = height;

            SceneRoot.Width = width;
            SceneRoot.Height = height;

            PageShadow.Width = width;
            PageShadow.Height = height;
            Canvas.SetLeft(PageShadow, 7);
            Canvas.SetTop(PageShadow, 7);

            PageBackground.Width = width;
            PageBackground.Height = height;
            Canvas.SetLeft(PageBackground, 0);
            Canvas.SetTop(PageBackground, 0);

            ObjectCanvas.Width = width;
            ObjectCanvas.Height = height;
            _objectClip.Rect = new Rect(0, 0, width, height);
            if (!ReferenceEquals(ObjectCanvas.Clip, _objectClip))
            {
                ObjectCanvas.Clip = _objectClip;
            }
        }

        if (!string.Equals(_pageBackground, document.Canvas.Background, StringComparison.OrdinalIgnoreCase))
        {
            _pageBackground = document.Canvas.Background;
            PageBackground.Background = ColorHelper.Brush(_pageBackground);
        }

        UpdateGrid(width, height);
        UpdateCheckerboard(width, height);
    }

    private void UpdateCheckerboard(double width, double height)
    {
        if (ColorHelper.FromHex(_viewModel.Document.Canvas.Background).A != 0)
        {
            CheckerCanvas.Visibility = Visibility.Collapsed;
            return;
        }

        var needsRebuild =
            Math.Abs(CheckerCanvas.Width - width) > 0.5 ||
            Math.Abs(CheckerCanvas.Height - height) > 0.5;
        CheckerCanvas.Width = width;
        CheckerCanvas.Height = height;
        CheckerCanvas.Visibility = Visibility.Visible;
        if (!needsRebuild && CheckerCanvas.Children.Count > 0)
        {
            return;
        }

        CheckerCanvas.Children.Clear();
        const double Square = 40;
        var light = new SolidColorBrush(CanvasBackgroundPalette.CheckerLightColor);
        var dark = new SolidColorBrush(CanvasBackgroundPalette.CheckerDarkColor);
        CheckerCanvas.Children.Add(new Rectangle
        {
            Width = width,
            Height = height,
            Fill = light,
            IsHitTestVisible = false,
        });

        var darkGeometry = new PathGeometry();
        for (var y = 0.0; y < height; y += Square)
        {
            var yEnd = Math.Min(y + Square, height);
            var row = (int)(y / Square);
            for (var x = (row % 2 == 0 ? Square : 0.0); x < width; x += Square * 2)
            {
                var xEnd = Math.Min(x + Square, width);
                var figure = new PathFigure
                {
                    StartPoint = new Point(x, y),
                    IsClosed = true,
                    IsFilled = true,
                };
                figure.Segments.Add(new LineSegment { Point = new Point(xEnd, y) });
                figure.Segments.Add(new LineSegment { Point = new Point(xEnd, yEnd) });
                figure.Segments.Add(new LineSegment { Point = new Point(x, yEnd) });
                darkGeometry.Figures.Add(figure);
            }
        }

        CheckerCanvas.Children.Add(new XamlPath
        {
            Data = darkGeometry,
            Fill = dark,
            IsHitTestVisible = false,
        });
    }

    private void UpdateGrid(double width, double height)
    {
        var showGrid = _settings.Current.ShowGrid;
        if (_gridInitialized &&
            Math.Abs(_gridWidth - width) < 0.5 &&
            Math.Abs(_gridHeight - height) < 0.5 &&
            _gridShowGrid == showGrid)
        {
            return;
        }

        _gridInitialized = true;
        _gridWidth = width;
        _gridHeight = height;
        _gridShowGrid = showGrid;

        GridCanvas.Children.Clear();
        GridCanvas.Width = width;
        GridCanvas.Height = height;
        if (!showGrid)
        {
            return;
        }

        var minorGeometry = new PathGeometry();
        var majorGeometry = new PathGeometry();
        for (var x = GridSize; x < width; x += GridSize)
        {
            var isMajor = Math.Abs(x % MajorGridSize) < 0.001;
            var target = isMajor ? majorGeometry : minorGeometry;
            var figure = new PathFigure
            {
                StartPoint = new Point(x, 0),
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new LineSegment { Point = new Point(x, height) });
            target.Figures.Add(figure);
        }

        for (var y = GridSize; y < height; y += GridSize)
        {
            var isMajor = Math.Abs(y % MajorGridSize) < 0.001;
            var target = isMajor ? majorGeometry : minorGeometry;
            var figure = new PathFigure
            {
                StartPoint = new Point(0, y),
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new LineSegment { Point = new Point(width, y) });
            target.Figures.Add(figure);
        }

        if (minorGeometry.Figures.Count > 0)
        {
            GridCanvas.Children.Add(new XamlPath
            {
                Data = minorGeometry,
                Stroke = new SolidColorBrush(Color.FromArgb(26, 96, 96, 96)),
                StrokeThickness = 1,
                IsHitTestVisible = false,
            });
        }

        if (majorGeometry.Figures.Count > 0)
        {
            GridCanvas.Children.Add(new XamlPath
            {
                Data = majorGeometry,
                Stroke = new SolidColorBrush(Color.FromArgb(56, 96, 96, 96)),
                StrokeThickness = 1.2,
                IsHitTestVisible = false,
            });
        }
    }

    private FrameworkElement GetOrCreateVisual(SceneObject item)
    {
        if (_visuals.TryGetValue(item.Id, out var existing))
        {
            return existing;
        }

        FrameworkElement visual = item switch
        {
            ShapeObject shape => CreateShapeVisual(shape),
            TextObject => CreateTextVisual(),
            ImageObject => new Image { Stretch = Stretch.Fill, IsHitTestVisible = false },
            PathObject => new XamlPath { IsHitTestVisible = false },
            PolygonObject => new XamlPath { IsHitTestVisible = false },
            _ => new Border { IsHitTestVisible = false },
        };

        visual.IsHitTestVisible = false;
        ObjectCanvas.Children.Add(visual);
        _visuals[item.Id] = visual;
        return visual;
    }

    private static FrameworkElement CreateShapeVisual(ShapeObject shape)
    {
        return shape.Kind switch
        {
            ShapeKind.Rectangle or ShapeKind.RoundedRectangle => new Rectangle { IsHitTestVisible = false },
            ShapeKind.Ellipse => new Ellipse { IsHitTestVisible = false },
            _ => new XamlPath { IsHitTestVisible = false },
        };
    }

    private void UpdateVisualTransform(FrameworkElement visual, SceneObject item)
    {
        visual.RenderTransformOrigin = new Point(0, 0);
        visual.RenderTransform = new MatrixTransform { Matrix = ToXamlMatrix(item.Transform.ToMatrix()) };
        _visualStates.Remove(item.Id);
    }

    private void UpdateVisual(FrameworkElement visual, SceneObject item)
    {
        visual.Opacity = Math.Clamp(item.Opacity, 0, 1);
        visual.Visibility = item.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        UpdateVisualTransform(visual, item);

        switch (item)
        {
            case ShapeObject shape when visual is Rectangle rectangle:
                UpdateRectangle(rectangle, shape);
                break;
            case ShapeObject shape when visual is Ellipse ellipse:
                UpdateEllipse(ellipse, shape);
                break;
            case ShapeObject shape when visual is XamlPath path:
                UpdateShapePath(path, shape);
                break;
            case TextObject text when visual is Canvas textContainer && textContainer.Children.Count > 0 && textContainer.Children[0] is TextBlock textBlock:
                UpdateTextBlock(textContainer, textBlock, text);
                break;
            case ImageObject image when visual is Image imageControl:
                UpdateImage(imageControl, image);
                break;
            case PathObject freehand when visual is XamlPath path:
                UpdateFreehandPath(path, freehand);
                break;
            case PolygonObject polygon when visual is XamlPath path:
                UpdatePolygonPath(path, polygon);
                break;
        }
    }

    private void UpdateRectangle(Rectangle rectangle, ShapeObject shape)
    {
        rectangle.Width = shape.Transform.Width;
        rectangle.Height = shape.Transform.Height;
        rectangle.RadiusX = shape.Kind == ShapeKind.RoundedRectangle ? shape.CornerRadius : 0;
        rectangle.RadiusY = rectangle.RadiusX;
        ApplyShapeStyle(rectangle, shape);
    }

    private void UpdateEllipse(Ellipse ellipse, ShapeObject shape)
    {
        ellipse.Width = shape.Transform.Width;
        ellipse.Height = shape.Transform.Height;
        ApplyShapeStyle(ellipse, shape);
    }

    private static void ApplyStrokeStyle(
        Shape shape,
        string? strokeHex,
        bool isStroked,
        double strokeWidth,
        string? dash,
        double minStrokeWidth = 0)
    {
        shape.Stroke = isStroked ? ColorHelper.Brush(strokeHex) : null;
        shape.StrokeThickness = Math.Max(minStrokeWidth, strokeWidth);
        shape.StrokeStartLineCap = PenLineCap.Round;
        shape.StrokeEndLineCap = PenLineCap.Round;
        shape.StrokeLineJoin = PenLineJoin.Round;
        shape.StrokeDashCap = PenLineCap.Round;

        var dashKey = dash is "dash" or "dot" ? dash : "solid";
        if (!string.Equals(shape.Tag as string, dashKey, StringComparison.Ordinal))
        {
            shape.Tag = dashKey;
            shape.StrokeDashArray = dashKey switch
            {
                "dash" => new DoubleCollection { 4, 2 },
                "dot" => new DoubleCollection { 1, 1 },
                _ => null,
            };
        }
    }

    private void ApplyShapeStyle(Shape shape, ShapeObject model)
    {
        shape.Fill = model.IsFilled ? ColorHelper.Brush(model.Fill) : null;
        ApplyStrokeStyle(shape, model.Stroke, model.IsStroked, model.StrokeWidth, model.Dash);
    }

    private void UpdateShapePath(XamlPath path, ShapeObject shape)
    {
        path.Data = BuildShapeGeometry(shape);
        ApplyShapeStyle(path, shape);
    }

    private FontFamily GetCachedFontFamily(string familyName)
    {
        if (!_fontFamilies.TryGetValue(familyName, out var family))
        {
            family = new FontFamily(familyName);
            _fontFamilies[familyName] = family;
        }

        return family;
    }

    private static Canvas CreateTextVisual()
    {
        var container = new Canvas { IsHitTestVisible = false };
        container.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        });
        return container;
    }

    private void UpdateTextBlock(Canvas container, TextBlock block, TextObject model)
    {
        container.Width = model.Transform.Width;
        container.Height = model.Transform.Height;

        block.Width = model.Transform.Width;
        block.Height = double.NaN;
        block.Text = model.Text;
        block.FontFamily = GetCachedFontFamily(model.FontFamily);
        block.FontSize = Math.Clamp(model.FontSize, 6, TextObject.MaxFontSize);
        block.FontWeight = ToFontWeight(SelectionPropertyService.GetEffectiveFontWeight(model));
        block.FontStyle = model.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
        block.TextDecorations = model.Underline ? Windows.UI.Text.TextDecorations.Underline : Windows.UI.Text.TextDecorations.None;
        block.Foreground = ColorHelper.Brush(model.Color);
        block.TextAlignment = model.Align switch
        {
            TextAlign.Center => TextAlignment.Center,
            TextAlign.Right => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
        block.TextWrapping = TextWrapping.Wrap;

        var layout = ExportTextLayout.GetCanvasLayout(model);
        if (layout.IsMultiLine)
        {
            block.LineHeight = Math.Max(1, model.FontSize * model.LineSpacing);
            block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        }
        else
        {
            block.LineHeight = 0;
            block.LineStackingStrategy = LineStackingStrategy.MaxHeight;
        }

        block.Margin = new Thickness(0);
        block.VerticalAlignment = VerticalAlignment.Top;
        block.IsTextSelectionEnabled = false;

        Canvas.SetLeft(block, 0);
        Canvas.SetTop(block, layout.TopOffset);
    }

    private static int GetFontWeightIndex(int weight)
    {
        return weight switch
        {
            <= 300 => 0,
            <= 400 => 1,
            <= 600 => 2,
            <= 700 => 3,
            _ => 4,
        };
    }

    private static Windows.UI.Text.FontWeight ToFontWeight(int weight)
    {
        return weight switch
        {
            <= 300 => Microsoft.UI.Text.FontWeights.Light,
            <= 400 => Microsoft.UI.Text.FontWeights.Normal,
            <= 600 => Microsoft.UI.Text.FontWeights.SemiBold,
            <= 700 => Microsoft.UI.Text.FontWeights.Bold,
            _ => Microsoft.UI.Text.FontWeights.Black,
        };
    }

    private void UpdateImage(Image image, ImageObject model)
    {
        image.Width = model.Transform.Width;
        image.Height = model.Transform.Height;
        var asset = _assets.Find(model.AssetId);
        image.Source = asset?.Bitmap;
        image.Opacity = asset is null ? 0.25 : Math.Clamp(model.Opacity, 0, 1);
    }

    private void UpdateFreehandPath(XamlPath path, PathObject model)
    {
        path.Data = BuildFreehandGeometry(model);
        path.Fill = null;
        ApplyStrokeStyle(path, model.Stroke, isStroked: true, model.StrokeWidth, model.Dash, minStrokeWidth: 0.5);
    }

    private static Geometry BuildShapeGeometry(ShapeObject shape)
    {
        if (shape.Kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            return CreatePolygonGeometry(ExportGeometry.BuildLinePoints(shape), closed: false);
        }

        return CreatePolygonGeometry(ExportGeometry.BuildShapePoints(shape), closed: true);
    }

    private static Geometry BuildFreehandGeometry(PathObject path)
    {
        return CreatePolygonGeometry(ExportGeometry.BuildFreehandPoints(path), closed: false);
    }

    private static Geometry CreatePolygonGeometry(IReadOnlyList<PointD> points, bool closed)
    {
        var geometry = new PathGeometry();
        if (points.Count == 0)
        {
            return geometry;
        }

        var figure = new PathFigure
        {
            StartPoint = new Point(points[0].X, points[0].Y),
            IsClosed = closed,
            IsFilled = closed,
        };
        for (var i = 1; i < points.Count; i++)
        {
            figure.Segments.Add(new LineSegment { Point = new Point(points[i].X, points[i].Y) });
        }

        geometry.Figures.Add(figure);
        return geometry;
    }

    private static Microsoft.UI.Xaml.Media.Matrix ToXamlMatrix(Matrix3x2 matrix)
    {
        return new Microsoft.UI.Xaml.Media.Matrix(
            matrix.M11,
            matrix.M12,
            matrix.M21,
            matrix.M22,
            matrix.M31,
            matrix.M32);
    }

    // ---------------------------------------------------------------- view and overlay

    private Matrix3x2 ViewMatrix => Matrix3x2.CreateScale((float)_zoom) * Matrix3x2.CreateTranslation(_pan.X, _pan.Y);

    private PointD ScreenToWorld(Point point)
    {
        if (!Matrix3x2.Invert(ViewMatrix, out var inverse))
        {
            return new PointD(0, 0);
        }

        var result = Vector2.Transform(new Vector2((float)point.X, (float)point.Y), inverse);
        return new PointD(result.X, result.Y);
    }

    private Point WorldToScreen(PointD point)
    {
        var result = Vector2.Transform(new Vector2((float)point.X, (float)point.Y), ViewMatrix);
        return new Point(result.X, result.Y);
    }

    private void ApplyView()
    {
        ConstrainPan();
        SceneRoot.RenderTransformOrigin = new Point(0, 0);
        SceneRoot.RenderTransform = new MatrixTransform { Matrix = ToXamlMatrix(ViewMatrix) };

        var canvas = _viewModel.Document.Canvas;
        _previewClip.Rect = new Rect(
            _pan.X,
            _pan.Y,
            Math.Max(1, canvas.Width * _zoom),
            Math.Max(1, canvas.Height * _zoom));
        if (!ReferenceEquals(PreviewCanvas.Clip, _previewClip))
        {
            PreviewCanvas.Clip = _previewClip;
        }
        _isApplyingZoom = true;
        ZoomSlider.Value = Math.Clamp(_zoom * 100, ZoomSlider.Minimum, ZoomSlider.Maximum);
        _isApplyingZoom = false;
        ZoomText.Text = $"{_zoom * 100:0}%";
        RenderOverlay();
        UpdateChrome();
    }

    private void ConstrainPan()
    {
        if (CanvasHost.ActualWidth <= 0 || CanvasHost.ActualHeight <= 0)
        {
            return;
        }

        var canvas = _viewModel.Document.Canvas;
        var scaledWidth = Math.Max(1, canvas.Width * _zoom);
        var scaledHeight = Math.Max(1, canvas.Height * _zoom);
        var visibleWidth = Math.Min(MinimumVisiblePage, scaledWidth);
        var visibleHeight = Math.Min(MinimumVisiblePage, scaledHeight);
        _pan.X = (float)Math.Clamp(
            _pan.X,
            visibleWidth - scaledWidth,
            CanvasHost.ActualWidth - visibleWidth);
        _pan.Y = (float)Math.Clamp(
            _pan.Y,
            visibleHeight - scaledHeight,
            CanvasHost.ActualHeight - visibleHeight);
    }

    private void FitToPage()
    {
        if (CanvasHost.ActualWidth < 20 || CanvasHost.ActualHeight < 20)
        {
            return;
        }

        var document = _viewModel.Document;
        var availableWidth = Math.Max(40, CanvasHost.ActualWidth - 100);
        var availableHeight = Math.Max(40, CanvasHost.ActualHeight - 100);
        _zoom = Math.Clamp(
            Math.Min(availableWidth / Math.Max(1, document.Canvas.Width), availableHeight / Math.Max(1, document.Canvas.Height)),
            0.1,
            2.0);
        _pan = new Vector2(
            (float)((CanvasHost.ActualWidth - (document.Canvas.Width * _zoom)) / 2),
            (float)((CanvasHost.ActualHeight - (document.Canvas.Height * _zoom)) / 2));
        _hasFitted = true;
        ApplyView();
    }

    private void RenderOverlay()
    {
        EnsureEditingPolygonStillValid();

        if (_isDrawingPolygon)
        {
            OverlayCanvas.Children.Clear();
            RenderPolygonDraftOverlay();
            return;
        }

        if (_editingPolygon is not null)
        {
            OverlayCanvas.Children.Clear();
            RenderPolygonEditOverlay(_editingPolygon);
            return;
        }

        var selection = _viewModel.Selection;
        if (selection.Count == 0)
        {
            _overlayRenderer.Hide(OverlayCanvas);
            HideSelectionActions();
            return;
        }

        if (selection.Count > 1)
        {
            var bounds = _viewModel.GetSelectionBounds();
            _overlayRenderer.RenderMultiSelection(
                OverlayCanvas,
                bounds,
                WorldToScreen,
                GetGroupHandleScreenPoints(bounds),
                GetGroupRotationHandleScreenPoints(bounds),
                _hoveredHandleIndex,
                _moveEdgeSnapPreview);
            PositionSelectionActions();
            return;
        }

        var selected = selection[0];
        var selectedLayer = _viewModel.Document.FindLayer(selected.LayerId);
        if (selected.IsLocked || !selected.IsVisible || selectedLayer is null || selectedLayer.IsLocked || !selectedLayer.IsVisible)
        {
            _overlayRenderer.Hide(OverlayCanvas);
            HideSelectionActions();
            return;
        }

        _overlayRenderer.RenderSingleSelection(
            OverlayCanvas,
            selected,
            WorldToScreen,
            GetHandleScreenPoints(selected),
            GetRotationHandleScreenPoints(selected),
            _hoveredHandleIndex,
            _moveEdgeSnapPreview);
        PositionSelectionActions();
    }

    private void RenderEdgeSnapMarker(PointD world)
    {
        var screen = WorldToScreen(world);
        var brush = ColorHelper.Brush("#FFF08000");
        var ring = new Ellipse
        {
            Width = 16,
            Height = 16,
            Fill = ColorHelper.Brush("#30F08000"),
            Stroke = brush,
            StrokeThickness = 2,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(ring, screen.X - 8);
        Canvas.SetTop(ring, screen.Y - 8);
        OverlayCanvas.Children.Add(ring);

        var dot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = brush,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(dot, screen.X - 3);
        Canvas.SetTop(dot, screen.Y - 3);
        OverlayCanvas.Children.Add(dot);
    }

    private static InputSystemCursorShape GetHandleCursor(int handle)
    {
        return handle switch
        {
            0 or 4 => InputSystemCursorShape.SizeNorthwestSoutheast,
            2 or 6 => InputSystemCursorShape.SizeNortheastSouthwest,
            1 or 5 => InputSystemCursorShape.SizeNorthSouth,
            3 or 7 => InputSystemCursorShape.SizeWestEast,
            8 => InputSystemCursorShape.SizeAll,
            _ => InputSystemCursorShape.Arrow,
        };
    }

    private void PositionSelectionActions()
    {
        if (!_viewModel.HasSelection || _dragMode != DragMode.None || _isPanning)
        {
            HideSelectionActions();
            return;
        }

        var multi = _viewModel.Selection.Count > 1;
        ActionRotateButton.Visibility = Visibility.Visible;
        ActionFlipHorizontalButton.Visibility = Visibility.Visible;
        ActionFlipVerticalButton.Visibility = Visibility.Visible;

        var bounds = _viewModel.GetSelectionBounds();
        var topLeft = WorldToScreen(new PointD(bounds.X, bounds.Y));
        var topRight = WorldToScreen(new PointD(bounds.Right, bounds.Y));
        var bottomLeft = WorldToScreen(new PointD(bounds.X, bounds.Bottom));

        SelectionActions.Visibility = Visibility.Visible;
        var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1;
        if (!_selectionActionsMeasured ||
            _selectionActionsMulti != multi ||
            Math.Abs(_selectionActionsScale - scale) > 0.001)
        {
            SelectionActions.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _selectionActionsSize = SelectionActions.DesiredSize;
            _selectionActionsMulti = multi;
            _selectionActionsScale = scale;
            _selectionActionsMeasured = true;
        }

        var size = _selectionActionsSize;
        var centerX = (topLeft.X + topRight.X) / 2;
        var left = Math.Clamp(
            centerX - (size.Width / 2),
            8,
            Math.Max(8, CanvasHost.ActualWidth - size.Width - 8));
        var top = bottomLeft.Y + 12;
        if (top + size.Height > CanvasHost.ActualHeight - 8)
        {
            top = Math.Max(8, topLeft.Y - size.Height - 12);
        }

        Canvas.SetLeft(SelectionActions, left);
        Canvas.SetTop(SelectionActions, top);
    }

    private void HideSelectionActions()
    {
        SelectionActions.Visibility = Visibility.Collapsed;
    }

    private static bool IsLineShape(SceneObject item)
    {
        return item is ShapeObject { Kind: ShapeKind.Line or ShapeKind.Arrow };
    }

    private Point[] GetHandleScreenPoints(SceneObject item)
    {
        var transform = item.Transform;
        if (IsLineShape(item))
        {
            return
            [
                WorldToScreen(transform.LocalToWorld(new PointD(0, 0))),
                WorldToScreen(transform.LocalToWorld(new PointD(transform.Width, transform.Height))),
            ];
        }

        var local = new[]
        {
            new PointD(0, 0),
            new PointD(transform.Width / 2, 0),
            new PointD(transform.Width, 0),
            new PointD(transform.Width, transform.Height / 2),
            new PointD(transform.Width, transform.Height),
            new PointD(transform.Width / 2, transform.Height),
            new PointD(0, transform.Height),
            new PointD(0, transform.Height / 2),
        };

        return local.Select(point => WorldToScreen(transform.LocalToWorld(point))).ToArray();
    }

    private (Point Anchor, Point Handle)? GetRotationHandleScreenPoints(SceneObject item)
    {
        if (IsLineShape(item))
        {
            return null;
        }

        var transform = item.Transform;
        var offset = 24 / Math.Max(0.1, _zoom);
        var anchorY = transform.FlipV ? transform.Height : 0;
        var handleY = transform.FlipV ? transform.Height + offset : -offset;
        var anchor = WorldToScreen(transform.LocalToWorld(new PointD(transform.Width / 2, anchorY)));
        var handle = WorldToScreen(transform.LocalToWorld(new PointD(transform.Width / 2, handleY)));
        return (anchor, handle);
    }

    private int HitTestHandle(SceneObject item, Point screenPoint)
    {
        if (item.IsLocked)
        {
            return -1;
        }

        var hitRadius = IsLineShape(item) ? HandleRadius + 2 : HandleRadius;
        var handles = GetHandleScreenPoints(item);
        for (var i = 0; i < handles.Length; i++)
        {
            if (Distance(handles[i], screenPoint) <= hitRadius)
            {
                return i;
            }
        }

        var rotate = GetRotationHandleScreenPoints(item);
        if (rotate is not null && Distance(rotate.Value.Handle, screenPoint) <= HandleRadius + 3)
        {
            return 8;
        }

        return -1;
    }

    private Point[] GetGroupHandleScreenPoints(RectD bounds)
    {
        var local = new[]
        {
            new PointD(bounds.X, bounds.Y),
            new PointD(bounds.CenterX, bounds.Y),
            new PointD(bounds.Right, bounds.Y),
            new PointD(bounds.Right, bounds.CenterY),
            new PointD(bounds.Right, bounds.Bottom),
            new PointD(bounds.CenterX, bounds.Bottom),
            new PointD(bounds.X, bounds.Bottom),
            new PointD(bounds.X, bounds.CenterY),
        };

        return local.Select(WorldToScreen).ToArray();
    }

    private (Point Anchor, Point Handle) GetGroupRotationHandleScreenPoints(RectD bounds)
    {
        var offset = 24 / Math.Max(0.1, _zoom);
        var anchor = WorldToScreen(new PointD(bounds.CenterX, bounds.Y));
        var handle = WorldToScreen(new PointD(bounds.CenterX, bounds.Y - offset));
        return (anchor, handle);
    }

    private int HitTestGroupHandle(RectD bounds, Point screenPoint)
    {
        var handles = GetGroupHandleScreenPoints(bounds);
        for (var i = 0; i < handles.Length; i++)
        {
            if (Distance(handles[i], screenPoint) <= HandleRadius)
            {
                return i;
            }
        }

        var rotate = GetGroupRotationHandleScreenPoints(bounds);
        if (Distance(rotate.Handle, screenPoint) <= HandleRadius + 3)
        {
            return 8;
        }

        return -1;
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }


    private void ZoomSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isApplyingZoom)
        {
            return;
        }

        SetZoomAtCenter(e.NewValue / 100);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        SetZoomAtCenter(_zoom * 1.25);
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        SetZoomAtCenter(_zoom / 1.25);
    }

    private void Zoom100_Click(object sender, RoutedEventArgs e)
    {
        SetZoomAtCenter(1.0);
    }

    private void SetZoomAtCenter(double zoom)
    {
        var center = new Point(CanvasHost.ActualWidth / 2, CanvasHost.ActualHeight / 2);
        var world = ScreenToWorld(center);
        _zoom = Math.Clamp(zoom, 0.1, 8);
        var after = WorldToScreen(world);
        _pan += new Vector2(
            (float)(center.X - after.X),
            (float)(center.Y - after.Y));
        ApplyView();
    }

    private void FitButton_Click(object sender, RoutedEventArgs e)
    {
        FitToPage();
    }

}

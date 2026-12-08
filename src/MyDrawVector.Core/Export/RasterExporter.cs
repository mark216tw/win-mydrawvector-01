using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using SkiaSharp;

namespace MyDrawVector.Core.Export;

public static class RasterExporter
{
    public static byte[] ExportPng(
        Document document,
        IReadOnlyDictionary<string, byte[]> assets,
        double scale = 2.0)
    {
        return Export(document, assets, SKEncodedImageFormat.Png, scale, quality: 100, opaqueFallback: false);
    }

    public static byte[] ExportJpeg(
        Document document,
        IReadOnlyDictionary<string, byte[]> assets,
        double scale = 2.0,
        int quality = 92)
    {
        return Export(document, assets, SKEncodedImageFormat.Jpeg, scale, Math.Clamp(quality, 1, 100), opaqueFallback: true);
    }

    private static byte[] Export(
        Document document,
        IReadOnlyDictionary<string, byte[]> assets,
        SKEncodedImageFormat format,
        double scale,
        int quality,
        bool opaqueFallback)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(assets);

        var safeScale = Math.Clamp(scale, 0.25, 8.0);
        var width = Math.Max(1, document.Canvas.Width);
        var height = Math.Max(1, document.Canvas.Height);
        var pixelWidth = Math.Max(1, (int)Math.Round(width * safeScale));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * safeScale));

        var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info)
            ?? throw new InvalidOperationException("無法建立離線算圖緩衝區。");
        var canvas = surface.Canvas;
        canvas.Clear(opaqueFallback ? SKColors.White : SKColors.Transparent);
        canvas.Scale((float)safeScale, (float)safeScale);

        DrawBackground(canvas, document, width, height);
        canvas.ClipRect(new SKRect(0, 0, (float)width, (float)height));

        var layersById = new Dictionary<string, Layer>(document.Layers.Count, StringComparer.Ordinal);
        foreach (var layer in document.Layers)
        {
            layersById[layer.Id] = layer;
        }

        foreach (var sceneObject in document.OrderedObjects())
        {
            if (!sceneObject.IsVisible)
            {
                continue;
            }

            if (layersById.TryGetValue(sceneObject.LayerId, out var layer) && !layer.IsVisible)
            {
                continue;
            }

            DrawObject(canvas, document, sceneObject, assets);
        }

        canvas.Flush();
        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(format, quality)
            ?? throw new InvalidOperationException("無法編碼輸出圖片。");
        return encoded.ToArray();
    }

    private static void DrawBackground(SKCanvas canvas, Document document, double width, double height)
    {
        var background = ExportColor.Parse(document.Canvas.Background);
        if (background.A == 0)
        {
            return;
        }

        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = ToSKColor(background),
            IsAntialias = false,
        };
        canvas.DrawRect(0, 0, (float)width, (float)height, paint);
    }

    private static void DrawObject(
        SKCanvas canvas,
        Document document,
        SceneObject sceneObject,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        var opacity = Math.Clamp(sceneObject.Opacity, 0, 1);
        if (opacity <= 0)
        {
            return;
        }

        var transform = sceneObject.Transform;
        canvas.Save();
        canvas.Translate((float)transform.CenterX, (float)transform.CenterY);
        canvas.RotateDegrees((float)transform.Rotation);
        canvas.Scale(transform.FlipH ? -1f : 1f, transform.FlipV ? -1f : 1f);
        canvas.Translate((float)(-transform.Width / 2), (float)(-transform.Height / 2));

        switch (sceneObject)
        {
            case ShapeObject shape:
                DrawShape(canvas, shape, opacity);
                break;
            case TextObject text:
                DrawText(canvas, text, opacity);
                break;
            case ImageObject image:
                DrawImage(canvas, document, image, assets, opacity);
                break;
            case PathObject path:
                DrawFreehand(canvas, path, opacity);
                break;
            case PolygonObject polygon:
                DrawPolygon(canvas, polygon, opacity);
                break;
        }

        canvas.Restore();
    }

    private static void DrawShape(SKCanvas canvas, ShapeObject shape, double opacity)
    {
        var width = (float)Math.Max(1, shape.Transform.Width);
        var height = (float)Math.Max(1, shape.Transform.Height);
        var isLine = shape.Kind is ShapeKind.Line or ShapeKind.Arrow;

        using var fillPaint = !isLine && shape.IsFilled ? CreateFillPaint(shape.Fill, opacity) : null;
        using var strokePaint = shape.IsStroked && shape.StrokeWidth > 0
            ? CreateStrokePaint(shape.Stroke, shape.StrokeWidth, shape.Dash, opacity)
            : null;
        if (fillPaint is null && strokePaint is null)
        {
            return;
        }

        if (shape.Kind is ShapeKind.Rectangle or ShapeKind.RoundedRectangle)
        {
            var rect = new SKRect(0, 0, width, height);
            var radius = (float)ExportGeometry.RoundedRadius(shape);
            if (radius > 0)
            {
                if (fillPaint is not null)
                {
                    canvas.DrawRoundRect(rect, radius, radius, fillPaint);
                }

                if (strokePaint is not null)
                {
                    canvas.DrawRoundRect(rect, radius, radius, strokePaint);
                }
            }
            else
            {
                if (fillPaint is not null)
                {
                    canvas.DrawRect(rect, fillPaint);
                }

                if (strokePaint is not null)
                {
                    canvas.DrawRect(rect, strokePaint);
                }
            }

            return;
        }

        if (shape.Kind == ShapeKind.Ellipse)
        {
            var rect = new SKRect(0, 0, width, height);
            if (fillPaint is not null)
            {
                canvas.DrawOval(rect, fillPaint);
            }

            if (strokePaint is not null)
            {
                canvas.DrawOval(rect, strokePaint);
            }

            return;
        }

        var points = isLine ? ExportGeometry.BuildLinePoints(shape) : ExportGeometry.BuildShapePoints(shape);
        if (points.Count < 2)
        {
            return;
        }

        using var skPath = new SKPath();
        skPath.MoveTo((float)points[0].X, (float)points[0].Y);
        for (var i = 1; i < points.Count; i++)
        {
            skPath.LineTo((float)points[i].X, (float)points[i].Y);
        }

        if (!isLine)
        {
            skPath.Close();
        }

        if (fillPaint is not null)
        {
            canvas.DrawPath(skPath, fillPaint);
        }

        if (strokePaint is not null)
        {
            canvas.DrawPath(skPath, strokePaint);
        }
    }

    private static void DrawFreehand(SKCanvas canvas, PathObject path, double opacity)
    {
        var points = ExportGeometry.BuildFreehandPoints(path);
        if (points.Count < 2)
        {
            return;
        }

        using var strokePaint = CreateStrokePaint(path.Stroke, Math.Max(0.5, path.StrokeWidth), path.Dash, opacity);
        using var skPath = new SKPath();
        skPath.MoveTo((float)points[0].X, (float)points[0].Y);
        for (var i = 1; i < points.Count; i++)
        {
            skPath.LineTo((float)points[i].X, (float)points[i].Y);
        }

        canvas.DrawPath(skPath, strokePaint);
    }

    private static void DrawPolygon(SKCanvas canvas, PolygonObject polygon, double opacity)
    {
        var segments = PolygonGeometry.BuildSegments(polygon);
        if (segments.Count == 0)
        {
            return;
        }

        using var fillPaint = polygon.IsFilled ? CreateFillPaint(polygon.Fill, opacity) : null;
        using var strokePaint = polygon.IsStroked && polygon.StrokeWidth > 0
            ? CreateStrokePaint(polygon.Stroke, polygon.StrokeWidth, polygon.Dash, opacity)
            : null;
        if (fillPaint is null && strokePaint is null)
        {
            return;
        }

        using var skPath = new SKPath();
        skPath.MoveTo((float)segments[0].Start.X, (float)segments[0].Start.Y);
        foreach (var segment in segments)
        {
            if (segment.IsCurve)
            {
                skPath.CubicTo(
                    (float)segment.Control1.X,
                    (float)segment.Control1.Y,
                    (float)segment.Control2.X,
                    (float)segment.Control2.Y,
                    (float)segment.End.X,
                    (float)segment.End.Y);
            }
            else
            {
                skPath.LineTo((float)segment.End.X, (float)segment.End.Y);
            }
        }

        skPath.Close();

        if (fillPaint is not null)
        {
            canvas.DrawPath(skPath, fillPaint);
        }

        if (strokePaint is not null)
        {
            canvas.DrawPath(skPath, strokePaint);
        }
    }

    private static void DrawText(SKCanvas canvas, TextObject text, double opacity)
    {
        var layout = ExportTextLayout.Build(text);
        if (layout.Lines.Count == 0)
        {
            return;
        }

        var fontSize = Math.Clamp(text.FontSize, 6, TextObject.MaxFontSize);
        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        var typeface = ExportFontResolver.GetTypeface(text.FontFamily, weight, text.Italic);
        var color = ToSKColor(ExportColor.Parse(text.Color).WithOpacity(opacity));
        var width = (float)Math.Max(1, text.Transform.Width);
        var skAlign = text.Align switch
        {
            TextAlign.Center => SKTextAlign.Center,
            TextAlign.Right => SKTextAlign.Right,
            _ => SKTextAlign.Left,
        };
        var anchorX = text.Align switch
        {
            TextAlign.Center => width / 2f,
            TextAlign.Right => width,
            _ => 0f,
        };

        using var font = new SKFont(typeface, (float)fontSize)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
        };
        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = true,
        };

        for (var i = 0; i < layout.Lines.Count; i++)
        {
            var line = layout.Lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            var baselineY = (float)(layout.TopOffset + (i * layout.LineHeight) + layout.Baseline);
            canvas.DrawText(line, anchorX, baselineY, skAlign, font, paint);

            if (text.Underline)
            {
                var lineWidth = font.MeasureText(line);
                var startX = text.Align switch
                {
                    TextAlign.Center => (width - lineWidth) / 2f,
                    TextAlign.Right => width - lineWidth,
                    _ => 0f,
                };
                var underlineY = (float)(layout.TopOffset + (i * layout.LineHeight) + (fontSize * 0.94));
                using var underlinePaint = new SKPaint
                {
                    Color = color,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = (float)Math.Max(0.5, fontSize * 0.06),
                    IsAntialias = true,
                };
                canvas.DrawLine(startX, underlineY, startX + lineWidth, underlineY, underlinePaint);
            }
        }
    }

    private static void DrawImage(
        SKCanvas canvas,
        Document document,
        ImageObject image,
        IReadOnlyDictionary<string, byte[]> assets,
        double opacity)
    {
        var data = ExportAssets.Find(document, assets, image);
        if (data is null)
        {
            return;
        }

        try
        {
            using var skImage = SKImage.FromEncodedData(data);
            if (skImage is null)
            {
                return;
            }

            var dest = new SKRect(0, 0, (float)Math.Max(1, image.Transform.Width), (float)Math.Max(1, image.Transform.Height));
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            using var paint = new SKPaint
            {
                Color = SKColors.White.WithAlpha((byte)Math.Round(255 * opacity, MidpointRounding.AwayFromZero)),
                IsAntialias = true,
            };
            canvas.DrawImage(skImage, dest, sampling, paint);
        }
        catch (Exception)
        {
            // Unsupported image formats are skipped so they do not block export.
        }
    }

    private static SKPaint CreateFillPaint(string color, double opacity)
    {
        return new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = ToSKColor(ExportColor.Parse(color).WithOpacity(opacity)),
            IsAntialias = true,
        };
    }

    private static SKPaint CreateStrokePaint(string color, double width, string dash, double opacity)
    {
        var strokeWidth = (float)Math.Max(0.5, width);
        var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = ToSKColor(ExportColor.Parse(color).WithOpacity(opacity)),
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true,
        };

        if (dash == "dash")
        {
            paint.PathEffect = SKPathEffect.CreateDash([4f * strokeWidth, 2f * strokeWidth], 0f);
        }
        else if (dash == "dot")
        {
            paint.PathEffect = SKPathEffect.CreateDash([1f * strokeWidth, 1f * strokeWidth], 0f);
        }

        return paint;
    }

    private static SKColor ToSKColor(ExportColor color)
    {
        return new SKColor(color.R, color.G, color.B, color.A);
    }
}

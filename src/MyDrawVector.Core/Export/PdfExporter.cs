using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace MyDrawVector.Core.Export;

public static class PdfExporter
{
    private const double DipToPoint = 0.75;

    public static byte[] Export(
        Document document,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(assets);
        ExportFontResolver.EnsureRegistered();

        var width = Math.Max(1, document.Canvas.Width);
        var height = Math.Max(1, document.Canvas.Height);

        using var pdf = new PdfDocument();
        pdf.Info.Title = "MyDrawVector";
        var page = pdf.AddPage();
        page.Width = XUnit.FromPoint(width * DipToPoint);
        page.Height = XUnit.FromPoint(height * DipToPoint);

        using (var graphics = XGraphics.FromPdfPage(page))
        {
            graphics.ScaleTransform(DipToPoint);
            DrawBackground(graphics, document);
            graphics.IntersectClip(new XRect(0, 0, width, height));

            foreach (var layer in document.Layers.OrderBy(layer => layer.Order))
            {
                if (!layer.IsVisible)
                {
                    continue;
                }

                foreach (var sceneObject in document.ObjectsInLayer(layer.Id))
                {
                    if (!sceneObject.IsVisible)
                    {
                        continue;
                    }

                    DrawObject(graphics, document, sceneObject, assets);
                }
            }
        }

        using var stream = new MemoryStream();
        pdf.Save(stream, false);
        return stream.ToArray();
    }

    private static void DrawBackground(XGraphics graphics, Document document)
    {
        var background = ExportColor.Parse(document.Canvas.Background);
        if (background.A == 0)
        {
            return;
        }

        var brush = new XSolidBrush(ToXColor(background));
        graphics.DrawRectangle(brush, 0, 0, Math.Max(1, document.Canvas.Width), Math.Max(1, document.Canvas.Height));
    }

    private static void DrawObject(
        XGraphics graphics,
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
        graphics.Save();
        graphics.TranslateTransform(transform.CenterX, transform.CenterY);
        graphics.RotateTransform(transform.Rotation);
        graphics.ScaleTransform(transform.FlipH ? -1 : 1, transform.FlipV ? -1 : 1);
        graphics.TranslateTransform(-transform.Width / 2, -transform.Height / 2);

        switch (sceneObject)
        {
            case ShapeObject shape:
                DrawShape(graphics, shape, opacity);
                break;
            case TextObject text:
                DrawText(graphics, text, opacity);
                break;
            case ImageObject image:
                DrawImage(graphics, document, image, assets);
                break;
            case PathObject path:
                DrawFreehand(graphics, path, opacity);
                break;
            case PolygonObject polygon:
                DrawPolygon(graphics, polygon, opacity);
                break;
        }

        graphics.Restore();
    }

    private static void DrawShape(XGraphics graphics, ShapeObject shape, double opacity)
    {
        var width = Math.Max(1, shape.Transform.Width);
        var height = Math.Max(1, shape.Transform.Height);
        var fill = shape.IsFilled ? CreateBrush(shape.Fill, opacity) : null;
        var pen = shape.IsStroked ? CreatePen(shape.Stroke, shape.StrokeWidth, shape.Dash, opacity) : null;

        if (fill is null && pen is null)
        {
            return;
        }

        if (shape.Kind is ShapeKind.Rectangle or ShapeKind.RoundedRectangle)
        {
            if (shape.Kind == ShapeKind.RoundedRectangle)
            {
                DrawWithStyles(graphics, fill, pen, path =>
                {
                    var radius = ExportGeometry.RoundedRadius(shape);
                    path.AddRoundedRectangle(0, 0, width, height, radius, radius);
                });
            }
            else
            {
                DrawWithStyles(graphics, fill, pen, path => path.AddRectangle(0, 0, width, height));
            }

            return;
        }

        if (shape.Kind == ShapeKind.Ellipse)
        {
            DrawWithStyles(graphics, fill, pen, path => path.AddEllipse(0, 0, width, height));
            return;
        }

        var isLine = shape.Kind is ShapeKind.Line or ShapeKind.Arrow;
        var points = isLine ? ExportGeometry.BuildLinePoints(shape) : ExportGeometry.BuildShapePoints(shape);
        var xpoints = points.Select(point => new XPoint(point.X, point.Y)).ToArray();
        DrawWithStyles(graphics, isLine ? null : fill, pen, path =>
        {
            if (isLine)
            {
                path.AddLines(xpoints);
            }
            else
            {
                path.AddPolygon(xpoints);
            }
        });
    }

    private static void DrawFreehand(XGraphics graphics, PathObject path, double opacity)
    {
        var points = ExportGeometry.BuildFreehandPoints(path);
        if (points.Count < 2)
        {
            return;
        }

        var pen = CreatePen(path.Stroke, path.StrokeWidth, path.Dash, opacity);
        var pathData = new XGraphicsPath();
        pathData.AddLines(points.Select(point => new XPoint(point.X, point.Y)).ToArray());
        graphics.DrawPath(pen, pathData);
    }

    private static void DrawPolygon(XGraphics graphics, PolygonObject polygon, double opacity)
    {
        var segments = PolygonGeometry.BuildSegments(polygon);
        var points = PolygonGeometry.FlattenSegments(segments);
        if (points.Count < 3)
        {
            return;
        }

        var fill = polygon.IsFilled ? CreateBrush(polygon.Fill, opacity) : null;
        var pen = polygon.IsStroked ? CreatePen(polygon.Stroke, polygon.StrokeWidth, polygon.Dash, opacity) : null;
        if (fill is null && pen is null)
        {
            return;
        }

        var pathData = new XGraphicsPath();
        pathData.AddPolygon(points.Select(point => new XPoint(point.X, point.Y)).ToArray());
        if (fill is not null && pen is not null)
        {
            graphics.DrawPath(pen, fill, pathData);
        }
        else if (fill is not null)
        {
            graphics.DrawPath(fill, pathData);
        }
        else if (pen is not null)
        {
            graphics.DrawPath(pen, pathData);
        }
    }

    private static void DrawText(XGraphics graphics, TextObject text, double opacity)
    {
        var layout = ExportTextLayout.Build(text);
        if (layout.Lines.Count == 0)
        {
            return;
        }

        var fontSize = Math.Clamp(text.FontSize, 6, TextObject.MaxFontSize);
        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        var style = weight switch
        {
            >= 700 when text.Italic => XFontStyleEx.BoldItalic,
            >= 700 => XFontStyleEx.Bold,
            _ when text.Italic => XFontStyleEx.Italic,
            _ => XFontStyleEx.Regular,
        };

        var color = ExportColor.Parse(text.Color).WithOpacity(opacity);
        var brush = new XSolidBrush(ToXColor(color));
        var font = new XFont(string.IsNullOrWhiteSpace(text.FontFamily) ? "Segoe UI" : text.FontFamily, fontSize, style);
        var format = text.Align switch
        {
            TextAlign.Center => XStringFormats.TopCenter,
            TextAlign.Right => XStringFormats.TopRight,
            _ => XStringFormats.TopLeft,
        };

        var width = Math.Max(1, text.Transform.Width);
        for (var i = 0; i < layout.Lines.Count; i++)
        {
            var rect = new XRect(0, layout.TopOffset + (i * layout.LineHeight), width, layout.LineHeight);
            graphics.DrawString(layout.Lines[i], font, brush, rect, format);
        }

        if (!text.Underline)
        {
            return;
        }

        var underline = new XPen(ToXColor(color), Math.Max(0.5, fontSize * 0.06));
        for (var i = 0; i < layout.Lines.Count; i++)
        {
            var lineWidth = graphics.MeasureString(layout.Lines[i], font).Width;
            var startX = text.Align switch
            {
                TextAlign.Center => (width - lineWidth) / 2,
                TextAlign.Right => width - lineWidth,
                _ => 0,
            };
            var y = layout.TopOffset + (i * layout.LineHeight) + (fontSize * 0.94);
            graphics.DrawLine(underline, startX, y, startX + lineWidth, y);
        }
    }

    private static void DrawImage(
        XGraphics graphics,
        Document document,
        ImageObject image,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        var data = ExportAssets.Find(document, assets, image);
        if (data is null)
        {
            return;
        }

        try
        {
            using var stream = new MemoryStream(data);
            using var ximage = XImage.FromStream(stream);
            graphics.DrawImage(
                ximage,
                new XRect(0, 0, Math.Max(1, image.Transform.Width), Math.Max(1, image.Transform.Height)));
        }
        catch (Exception)
        {
            // Unsupported image formats are skipped so they do not block the rest of the export.
        }
    }

    private static void DrawWithStyles(
        XGraphics graphics,
        XBrush? fill,
        XPen? pen,
        Action<XGraphicsPath> buildPath)
    {
        var path = new XGraphicsPath();
        buildPath(path);
        if (fill is not null && pen is not null)
        {
            graphics.DrawPath(pen, fill, path);
        }
        else if (fill is not null)
        {
            graphics.DrawPath(fill, path);
        }
        else if (pen is not null)
        {
            graphics.DrawPath(pen, path);
        }
    }

    private static XSolidBrush CreateBrush(string color, double opacity)
    {
        return new XSolidBrush(ToXColor(ExportColor.Parse(color).WithOpacity(opacity)));
    }

    private static XPen CreatePen(string color, double width, string dash, double opacity)
    {
        var pen = new XPen(ToXColor(ExportColor.Parse(color).WithOpacity(opacity)), Math.Max(0.5, width))
        {
            LineCap = XLineCap.Round,
            LineJoin = XLineJoin.Round,
        };

        if (dash == "dash")
        {
            pen.DashStyle = XDashStyle.Custom;
            pen.DashPattern = [4, 2];
        }
        else if (dash == "dot")
        {
            pen.DashStyle = XDashStyle.Custom;
            pen.DashPattern = [1, 1];
        }

        return pen;
    }

    private static XColor ToXColor(ExportColor color)
    {
        return XColor.FromArgb(color.A, color.R, color.G, color.B);
    }
}


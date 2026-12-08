using System.Globalization;
using System.Text;
using System.Xml;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Export;

public static class SvgExporter
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XLinkNamespace = "http://www.w3.org/1999/xlink";

    public static string Export(
        Document document,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(assets);

        var canvas = document.Canvas;
        var width = Math.Max(1, canvas.Width);
        var height = Math.Max(1, canvas.Height);

        var builder = new StringBuilder();
        var settings = new XmlWriterSettings
        {
            Indent = true,
            OmitXmlDeclaration = false,
            Encoding = new UTF8Encoding(false),
            NewLineChars = "\n",
        };

        using (var writer = XmlWriter.Create(builder, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("svg", SvgNamespace);
            writer.WriteAttributeString("version", "1.1");
            writer.WriteAttributeString("width", Format(width));
            writer.WriteAttributeString("height", Format(height));
            writer.WriteAttributeString("viewBox", $"0 0 {Format(width)} {Format(height)}");

            WriteBackground(writer, document);
            foreach (var layer in document.Layers.OrderBy(layer => layer.Order))
            {
                if (!layer.IsVisible)
                {
                    continue;
                }

                writer.WriteStartElement("g", SvgNamespace);
                writer.WriteAttributeString("id", $"layer-{layer.Id}");
                if (!string.IsNullOrWhiteSpace(layer.Name))
                {
                    writer.WriteAttributeString("data-name", layer.Name);
                }

                foreach (var sceneObject in document.ObjectsInLayer(layer.Id))
                {
                    if (!sceneObject.IsVisible)
                    {
                        continue;
                    }

                    WriteObject(writer, document, sceneObject, assets);
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return builder.ToString();
    }

    private static void WriteBackground(XmlWriter writer, Document document)
    {
        var background = ExportColor.Parse(document.Canvas.Background);
        if (background.A == 0)
        {
            return;
        }

        writer.WriteStartElement("rect", SvgNamespace);
        writer.WriteAttributeString("x", "0");
        writer.WriteAttributeString("y", "0");
        writer.WriteAttributeString("width", Format(Math.Max(1, document.Canvas.Width)));
        writer.WriteAttributeString("height", Format(Math.Max(1, document.Canvas.Height)));
        writer.WriteAttributeString("fill", background.ToSvgHex());
        if (background.A < 255)
        {
            writer.WriteAttributeString("fill-opacity", background.ToSvgOpacity());
        }

        writer.WriteEndElement();
    }

    private static void WriteObject(
        XmlWriter writer,
        Document document,
        SceneObject sceneObject,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        var opacity = Math.Clamp(sceneObject.Opacity, 0, 1);
        if (opacity <= 0)
        {
            return;
        }

        writer.WriteStartElement("g", SvgNamespace);
        writer.WriteAttributeString("data-id", sceneObject.Id);
        if (opacity < 1)
        {
            writer.WriteAttributeString("opacity", Format(opacity));
        }

        writer.WriteAttributeString("transform", BuildTransform(sceneObject));

        switch (sceneObject)
        {
            case ShapeObject shape:
                WriteShape(writer, shape);
                break;
            case TextObject text:
                WriteText(writer, text);
                break;
            case ImageObject image:
                WriteImage(writer, document, image, assets);
                break;
            case PathObject path:
                WriteFreehand(writer, path);
                break;
            case PolygonObject polygon:
                WritePolygon(writer, polygon);
                break;
        }

        writer.WriteEndElement();
    }

    private static void WriteShape(XmlWriter writer, ShapeObject shape)
    {
        var width = Math.Max(1, shape.Transform.Width);
        var height = Math.Max(1, shape.Transform.Height);

        if (shape.Kind is ShapeKind.Rectangle or ShapeKind.RoundedRectangle)
        {
            writer.WriteStartElement("rect", SvgNamespace);
            writer.WriteAttributeString("x", "0");
            writer.WriteAttributeString("y", "0");
            writer.WriteAttributeString("width", Format(width));
            writer.WriteAttributeString("height", Format(height));

            var radius = ExportGeometry.RoundedRadius(shape);
            if (radius > 0)
            {
                writer.WriteAttributeString("rx", Format(radius));
                writer.WriteAttributeString("ry", Format(radius));
            }

            WriteStrokeFill(writer, shape.Fill, shape.IsFilled, shape.Stroke, shape.StrokeWidth, shape.IsStroked, shape.Dash);
            writer.WriteEndElement();
            return;
        }

        if (shape.Kind == ShapeKind.Ellipse)
        {
            writer.WriteStartElement("ellipse", SvgNamespace);
            writer.WriteAttributeString("cx", Format(width / 2));
            writer.WriteAttributeString("cy", Format(height / 2));
            writer.WriteAttributeString("rx", Format(width / 2));
            writer.WriteAttributeString("ry", Format(height / 2));
            WriteStrokeFill(writer, shape.Fill, shape.IsFilled, shape.Stroke, shape.StrokeWidth, shape.IsStroked, shape.Dash);
            writer.WriteEndElement();
            return;
        }

        writer.WriteStartElement("path", SvgNamespace);
        var isLine = shape.Kind is ShapeKind.Line or ShapeKind.Arrow;
        var points = isLine ? ExportGeometry.BuildLinePoints(shape) : ExportGeometry.BuildShapePoints(shape);
        writer.WriteAttributeString("d", BuildPointPath(points, closed: !isLine));
        WriteStrokeFill(writer, shape.Fill, shape.IsFilled && !isLine, shape.Stroke, shape.StrokeWidth, shape.IsStroked, shape.Dash);
        writer.WriteEndElement();
    }

    private static void WriteFreehand(XmlWriter writer, PathObject path)
    {
        var points = ExportGeometry.BuildFreehandPoints(path);
        if (points.Count == 0)
        {
            return;
        }

        writer.WriteStartElement("path", SvgNamespace);
        writer.WriteAttributeString("d", BuildPointPath(points, closed: false));
        writer.WriteAttributeString("fill", "none");
        WriteStroke(writer, path.Stroke, path.StrokeWidth, path.Dash);
        writer.WriteEndElement();
    }

    private static void WritePolygon(XmlWriter writer, PolygonObject polygon)
    {
        var segments = PolygonGeometry.BuildSegments(polygon);
        if (segments.Count == 0)
        {
            return;
        }

        var builder = new StringBuilder();
        builder.Append("M ").Append(Format(segments[0].Start.X)).Append(' ').Append(Format(segments[0].Start.Y));
        foreach (var segment in segments)
        {
            if (segment.IsCurve)
            {
                builder.Append(" C ")
                    .Append(Format(segment.Control1.X)).Append(' ').Append(Format(segment.Control1.Y)).Append(" ")
                    .Append(Format(segment.Control2.X)).Append(' ').Append(Format(segment.Control2.Y)).Append(" ")
                    .Append(Format(segment.End.X)).Append(' ').Append(Format(segment.End.Y));
            }
            else
            {
                builder.Append(" L ").Append(Format(segment.End.X)).Append(' ').Append(Format(segment.End.Y));
            }
        }

        builder.Append(" Z");

        writer.WriteStartElement("path", SvgNamespace);
        writer.WriteAttributeString("d", builder.ToString());
        WriteStrokeFill(writer, polygon.Fill, polygon.IsFilled, polygon.Stroke, polygon.StrokeWidth, polygon.IsStroked, polygon.Dash);
        writer.WriteEndElement();
    }

    private static void WriteText(XmlWriter writer, TextObject text)
    {
        var layout = ExportTextLayout.Build(text);
        if (layout.Lines.Count == 0)
        {
            return;
        }

        writer.WriteStartElement("text", SvgNamespace);
        writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
        writer.WriteAttributeString("font-family", text.FontFamily);
        writer.WriteAttributeString("font-size", Format(Math.Clamp(text.FontSize, 6, TextObject.MaxFontSize)));

        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        writer.WriteAttributeString("font-weight", weight.ToString(CultureInfo.InvariantCulture));
        if (text.Italic)
        {
            writer.WriteAttributeString("font-style", "italic");
        }

        if (text.Underline)
        {
            writer.WriteAttributeString("text-decoration", "underline");
        }

        var color = ExportColor.Parse(text.Color);
        writer.WriteAttributeString("fill", color.ToSvgHex());
        if (color.A < 255)
        {
            writer.WriteAttributeString("fill-opacity", color.ToSvgOpacity());
        }

        var width = Math.Max(1, text.Transform.Width);
        var x = text.Align switch
        {
            TextAlign.Center => width / 2,
            TextAlign.Right => width,
            _ => 0,
        };
        writer.WriteAttributeString("text-anchor", text.Align switch
        {
            TextAlign.Center => "middle",
            TextAlign.Right => "end",
            _ => "start",
        });

        for (var i = 0; i < layout.Lines.Count; i++)
        {
            writer.WriteStartElement("tspan", SvgNamespace);
            writer.WriteAttributeString("x", Format(x));
            writer.WriteAttributeString("y", Format(layout.TopOffset + layout.Baseline + (i * layout.LineHeight)));
            writer.WriteString(layout.Lines[i]);
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private static void WriteImage(
        XmlWriter writer,
        Document document,
        ImageObject image,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        var data = ExportAssets.Find(document, assets, image);
        if (data is null)
        {
            return;
        }

        var mime = ExportAssets.GetMimeType(document, image, data);
        var uri = $"data:{mime};base64,{Convert.ToBase64String(data)}";

        writer.WriteStartElement("image", SvgNamespace);
        writer.WriteAttributeString("x", "0");
        writer.WriteAttributeString("y", "0");
        writer.WriteAttributeString("width", Format(Math.Max(1, image.Transform.Width)));
        writer.WriteAttributeString("height", Format(Math.Max(1, image.Transform.Height)));
        writer.WriteAttributeString("preserveAspectRatio", "none");
        writer.WriteAttributeString("href", uri);
        writer.WriteAttributeString("xlink", "href", XLinkNamespace, uri);
        writer.WriteEndElement();
    }

    private static void WriteStrokeFill(
        XmlWriter writer,
        string fill,
        bool isFilled,
        string stroke,
        double strokeWidth,
        bool isStroked,
        string dash)
    {
        var fillColor = ExportColor.Parse(fill);
        if (isFilled)
        {
            writer.WriteAttributeString("fill", fillColor.ToSvgHex());
            if (fillColor.A < 255)
            {
                writer.WriteAttributeString("fill-opacity", fillColor.ToSvgOpacity());
            }
        }
        else
        {
            writer.WriteAttributeString("fill", "none");
        }

        if (isStroked)
        {
            WriteStroke(writer, stroke, strokeWidth, dash);
        }
        else
        {
            writer.WriteAttributeString("stroke", "none");
        }
    }

    private static void WriteStroke(XmlWriter writer, string stroke, double strokeWidth, string dash)
    {
        var color = ExportColor.Parse(stroke);
        var width = Math.Max(0.5, strokeWidth);
        writer.WriteAttributeString("stroke", color.ToSvgHex());
        writer.WriteAttributeString("stroke-width", Format(width));
        writer.WriteAttributeString("stroke-linecap", "round");
        writer.WriteAttributeString("stroke-linejoin", "round");

        if (color.A < 255)
        {
            writer.WriteAttributeString("stroke-opacity", color.ToSvgOpacity());
        }

        var pattern = dash switch
        {
            "dash" => $"{Format(4 * width)} {Format(2 * width)}",
            "dot" => $"{Format(width)} {Format(width)}",
            _ => null,
        };
        if (pattern is not null)
        {
            writer.WriteAttributeString("stroke-dasharray", pattern);
        }
    }

    private static string BuildPointPath(IReadOnlyList<PointD> points, bool closed)
    {
        if (points.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.Append("M ").Append(Format(points[0].X)).Append(' ').Append(Format(points[0].Y));
        for (var i = 1; i < points.Count; i++)
        {
            builder.Append(" L ").Append(Format(points[i].X)).Append(' ').Append(Format(points[i].Y));
        }

        if (closed)
        {
            builder.Append(" Z");
        }

        return builder.ToString();
    }

    private static string BuildTransform(SceneObject sceneObject)
    {
        var transform = sceneObject.Transform;
        var flipX = transform.FlipH ? -1 : 1;
        var flipY = transform.FlipV ? -1 : 1;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"translate({Format(transform.CenterX)} {Format(transform.CenterY)}) rotate({Format(transform.Rotation)}) scale({flipX} {flipY}) translate({Format(-transform.Width / 2)} {Format(-transform.Height / 2)})");
    }

    private static string Format(double value)
    {
        return value.ToString("0.####", CultureInfo.InvariantCulture);
    }
}

using System.Text;
using System.Xml.Linq;
using MyDrawVector.Core.Export;
using MyDrawVector.Core.Models;
using Xunit;

namespace MyDrawVector.Core.Tests;

public sealed class ExportTests
{
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lK3Q6wAAAABJRU5ErkJggg==";

    [Fact]
    public void ExportColor_ParsesArgbRgbAndShortForms()
    {
        Assert.Equal(new ExportColor(255, 18, 52, 86), ExportColor.Parse("#FF123456"));
        Assert.Equal(new ExportColor(255, 18, 52, 86), ExportColor.Parse("#123456"));
        Assert.Equal(new ExportColor(255, 17, 34, 51), ExportColor.Parse("#123"));
        Assert.Equal(new ExportColor(128, 18, 52, 86), ExportColor.Parse("#80123456"));
        Assert.Equal(ExportColor.Black, ExportColor.Parse("not-a-color"));
    }

    [Fact]
    public void SvgExport_ProducesVectorMarkupAndSkipsHiddenContent()
    {
        var document = BuildSampleDocument();
        var svg = SvgExporter.Export(document, BuildAssets());

        var root = XDocument.Parse(svg).Root;
        Assert.NotNull(root);
        Assert.Equal("svg", root!.Name.LocalName);
        Assert.Equal("0 0 400 300", root.Attribute("viewBox")?.Value);
        Assert.Contains("rotate(30", svg, StringComparison.Ordinal);
        Assert.Contains("測試 &amp; &lt;圖&gt;", svg, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,", svg, StringComparison.Ordinal);
        Assert.Contains("stroke-dasharray", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden-object", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void SvgExport_TransparentCanvasHasNoBackgroundRectangle()
    {
        var document = BuildSampleDocument();
        document.Canvas.Background = "#00000000";

        var svg = SvgExporter.Export(document, BuildAssets());

        Assert.DoesNotContain("<rect x=\"0\" y=\"0\" width=\"400\" height=\"300\" fill=\"#", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void PdfExport_ProducesSinglePageVectorPdfWithEmbeddedFont()
    {
        var document = BuildSampleDocument();
        var bytes = PdfExporter.Export(document, BuildAssets());

        Assert.True(bytes.Length > 1000);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));

        var text = Encoding.Latin1.GetString(bytes);
        Assert.Contains("/Page", text, StringComparison.Ordinal);
        Assert.Contains("/MediaBox", text, StringComparison.Ordinal);
        Assert.Contains("/FontFile2", text, StringComparison.Ordinal);
    }

    private static Document BuildSampleDocument()
    {
        var document = Document.CreateDefault();
        document.Canvas.Width = 400;
        document.Canvas.Height = 300;
        document.Canvas.Background = "#FFFFFFFF";

        var visibleLayer = document.Layers[0];
        visibleLayer.Name = "可見圖層";

        var rectangle = new ShapeObject
        {
            Name = "旋轉矩形",
            LayerId = visibleLayer.Id,
            Kind = ShapeKind.RoundedRectangle,
            Fill = "#FF4F9CFF",
            Stroke = "#FF1F2937",
            StrokeWidth = 3,
            Dash = "dash",
            CornerRadius = 10,
        };
        rectangle.Transform.CenterX = 120;
        rectangle.Transform.CenterY = 100;
        rectangle.Transform.Width = 140;
        rectangle.Transform.Height = 80;
        rectangle.Transform.Rotation = 30;
        document.Objects.Add(rectangle);

        var star = new ShapeObject
        {
            Name = "星形",
            LayerId = visibleLayer.Id,
            Kind = ShapeKind.Star,
            Fill = "#FFFFCC00",
            Stroke = "#FF663300",
            StrokeWidth = 2,
        };
        star.Transform.CenterX = 300;
        star.Transform.CenterY = 90;
        star.Transform.Width = 90;
        star.Transform.Height = 90;
        document.Objects.Add(star);

        var text = new TextObject
        {
            Name = "文字",
            LayerId = visibleLayer.Id,
            Text = "測試 & <圖>\n第二行",
            FontFamily = "Microsoft JhengHei",
            FontSize = 20,
            Bold = true,
            Underline = true,
            Color = "#FF111827",
        };
        text.Transform.CenterX = 200;
        text.Transform.CenterY = 210;
        text.Transform.Width = 260;
        text.Transform.Height = 70;
        document.Objects.Add(text);

        var polygon = new PolygonObject
        {
            Name = "曲線多邊形",
            LayerId = visibleLayer.Id,
            Fill = "#FF22AA88",
            Stroke = "#FF112233",
            StrokeWidth = 2,
            IsFilled = true,
            IsStroked = true,
            Vertices =
            [
                new PolygonVertex(0.1, 0.2, isSmooth: true),
                new PolygonVertex(0.9, 0.1, isSmooth: true),
                new PolygonVertex(0.7, 0.9, isSmooth: false),
                new PolygonVertex(0.2, 0.8, isSmooth: false),
            ],
        };
        polygon.Transform.CenterX = 90;
        polygon.Transform.CenterY = 230;
        polygon.Transform.Width = 100;
        polygon.Transform.Height = 70;
        document.Objects.Add(polygon);

        var path = new PathObject
        {
            Name = "筆畫",
            LayerId = visibleLayer.Id,
            Stroke = "#FF2563EB",
            StrokeWidth = 4,
            Dash = "dot",
            Points =
            [
                new PointD(0.1, 0.8),
                new PointD(0.4, 0.2),
                new PointD(0.8, 0.7),
            ],
        };
        path.Transform.CenterX = 310;
        path.Transform.CenterY = 220;
        path.Transform.Width = 80;
        path.Transform.Height = 60;
        document.Objects.Add(path);

        var image = new ImageObject
        {
            Name = "圖片",
            LayerId = visibleLayer.Id,
            AssetId = "img_test",
        };
        image.Transform.CenterX = 330;
        image.Transform.CenterY = 170;
        image.Transform.Width = 40;
        image.Transform.Height = 40;
        document.Objects.Add(image);

        document.Assets.Add(new AssetInfo
        {
            Id = "img_test",
            FileName = "img_test.png",
            Width = 1,
            Height = 1,
        });

        var hiddenLayer = new Layer { Name = "隱藏圖層", Order = 1, IsVisible = false };
        document.Layers.Add(hiddenLayer);
        var hiddenObject = new ShapeObject
        {
            Name = "hidden-object",
            Id = "hidden-object",
            LayerId = hiddenLayer.Id,
            Kind = ShapeKind.Rectangle,
        };
        hiddenObject.Transform.CenterX = 50;
        hiddenObject.Transform.CenterY = 50;
        hiddenObject.Transform.Width = 20;
        hiddenObject.Transform.Height = 20;
        document.Objects.Add(hiddenObject);

        document.EnsureLayers();
        return document;
    }

    [Fact]
    public void RasterExporter_Png_PreservesTransparentBackgroundAndScale()
    {
        var document = BuildSampleDocument();
        document.Canvas.Background = "#00000000";

        var png = RasterExporter.ExportPng(document, BuildAssets(), scale: 2.0);

        Assert.True(png.Length > 8);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);
        using var bitmap = SkiaSharp.SKBitmap.Decode(png);
        Assert.NotNull(bitmap);
        Assert.Equal(800, bitmap.Width);
        Assert.Equal(600, bitmap.Height);
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
    }

    [Fact]
    public void RasterExporter_Jpeg_CompositesTransparentBackgroundOnWhite()
    {
        var document = BuildSampleDocument();
        document.Canvas.Background = "#00000000";

        var jpg = RasterExporter.ExportJpeg(document, BuildAssets(), scale: 1.0);

        Assert.True(jpg.Length > 4);
        Assert.Equal([0xFF, 0xD8], jpg[..2]);
        using var bitmap = SkiaSharp.SKBitmap.Decode(jpg);
        Assert.NotNull(bitmap);
        Assert.Equal(400, bitmap.Width);
        Assert.Equal(300, bitmap.Height);
        var corner = bitmap.GetPixel(0, 0);
        Assert.Equal(255, corner.Red);
        Assert.Equal(255, corner.Green);
        Assert.Equal(255, corner.Blue);
    }

    private static Dictionary<string, byte[]> BuildAssets()
    {
        return new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["img_test"] = Convert.FromBase64String(OnePixelPng),
        };
    }
}

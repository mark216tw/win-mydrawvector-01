using MyDrawVector.Core.Editing;
using MyDrawVector.Core.Models;
using Xunit;

namespace MyDrawVector.Core.Tests;

public sealed class SelectionPropertyTests
{
    [Fact]
    public void Summarize_ShapeAndPolygon_SharesFillAndStrokeNotCornerRadiusOrPolygon()
    {
        var shape = new ShapeObject
        {
            Kind = ShapeKind.RoundedRectangle,
            Fill = "#FF4F9CFF",
            Stroke = "#FF1F2937",
            StrokeWidth = 2,
            Dash = "solid",
            Opacity = 0.8,
        };
        var polygon = new PolygonObject
        {
            Fill = "#FFFF0000",
            Stroke = "#FF1F2937",
            StrokeWidth = 4,
            Dash = "solid",
            Opacity = 0.8,
        };

        var summary = SelectionPropertyService.Summarize([shape, polygon]);

        Assert.True(summary.IsMultiSelection);
        Assert.True(summary.HasCommonFill);
        Assert.True(summary.HasCommonStroke);
        Assert.True(summary.HasCommonStrokeToggle);
        Assert.False(summary.HasCommonCornerRadius);
        Assert.False(summary.HasCommonPolygon);
        Assert.False(summary.HasCommonPathOnly);
        Assert.False(summary.HasCommonText);

        Assert.False(summary.Opacity.IsMixed);
        Assert.Equal(0.8, summary.Opacity.Value, 4);
        Assert.True(summary.Fill.IsMixed);
        Assert.Equal("#FF4F9CFF", summary.Fill.Value);
        Assert.Equal("#FFFF0000", summary.Fill.SecondaryValue);
        Assert.False(summary.Stroke.IsMixed);
        Assert.True(summary.StrokeWidth.IsMixed);
        Assert.False(summary.Dash.IsMixed);
    }

    [Fact]
    public void Summarize_ShapeAndPath_SharesStrokeOnly()
    {
        var shape = new ShapeObject { Stroke = "#FF112233", StrokeWidth = 3, Dash = "dash" };
        var path = new PathObject { Stroke = "#FF112233", StrokeWidth = 3, Dash = "dot" };

        var summary = SelectionPropertyService.Summarize([shape, path]);

        Assert.False(summary.HasCommonFill);
        Assert.False(summary.HasCommonStrokeToggle);
        Assert.True(summary.HasCommonStroke);
        Assert.False(summary.HasCommonPathOnly);
        Assert.False(summary.Stroke.IsMixed);
        Assert.False(summary.StrokeWidth.IsMixed);
        Assert.True(summary.Dash.IsMixed);
    }

    [Fact]
    public void Summarize_AllRoundedRectangles_HasCommonCornerRadius()
    {
        var a = new ShapeObject { Kind = ShapeKind.RoundedRectangle, CornerRadius = 12 };
        var b = new ShapeObject { Kind = ShapeKind.RoundedRectangle, CornerRadius = 24 };

        var summary = SelectionPropertyService.Summarize([a, b]);

        Assert.True(summary.HasCommonCornerRadius);
        Assert.True(summary.CornerRadius.IsMixed);
    }

    [Fact]
    public void Summarize_ShapeAndText_OnlySharesUniversalProperties()
    {
        var shape = new ShapeObject { Opacity = 0.5 };
        var text = new TextObject { Opacity = 1.0 };

        var summary = SelectionPropertyService.Summarize([shape, text]);

        Assert.True(summary.HasSelection);
        Assert.False(summary.HasCommonFill);
        Assert.False(summary.HasCommonStroke);
        Assert.False(summary.HasCommonText);
        Assert.True(summary.Opacity.IsMixed);
    }

    [Fact]
    public void Summarize_MultipleTexts_SharesAllTextProperties()
    {
        var a = new TextObject
        {
            FontFamily = "Microsoft JhengHei",
            FontSize = 24,
            FontWeight = 700,
            Bold = true,
            Color = "#FF111827",
            Italic = true,
            Underline = false,
            Align = TextAlign.Left,
            LineSpacing = 1.2,
        };
        var b = new TextObject
        {
            FontFamily = "Microsoft JhengHei",
            FontSize = 36,
            FontWeight = 400,
            Bold = false,
            Color = "#FF111827",
            Italic = false,
            Underline = false,
            Align = TextAlign.Center,
            LineSpacing = 1.2,
        };

        var summary = SelectionPropertyService.Summarize([a, b]);

        Assert.True(summary.HasCommonText);
        Assert.False(summary.FontFamily.IsMixed);
        Assert.True(summary.FontSize.IsMixed);
        Assert.True(summary.FontWeight.IsMixed);
        Assert.True(summary.Bold.IsMixed);
        Assert.False(summary.TextColor.IsMixed);
        Assert.True(summary.Italic.IsMixed);
        Assert.False(summary.Underline.IsMixed);
        Assert.True(summary.TextAlign.IsMixed);
        Assert.False(summary.LineSpacing.IsMixed);
    }

    [Fact]
    public void ApplyBatchProperties_UpdatesAllMatchingObjectsAndTriggersUndoOnce()
    {
        var shape = new ShapeObject { Fill = "#FF000000", StrokeWidth = 2, Opacity = 1 };
        var polygon = new PolygonObject { Fill = "#FFFFFFFF", StrokeWidth = 5, Opacity = 0.5 };
        var path = new PathObject { Stroke = "#FF000000", StrokeWidth = 3, Opacity = 0.7 };
        SceneObject[] selection = [shape, polygon, path];

        var undoCount = 0;
        var opacityChanged = SelectionPropertyService.ApplyOpacity(selection, 0.4, () => undoCount++);
        Assert.True(opacityChanged);
        Assert.Equal(1, undoCount);
        Assert.All(selection, item => Assert.Equal(0.4, item.Opacity, 4));

        // Re-applying same value is a no-op and should not trigger undo.
        Assert.False(SelectionPropertyService.ApplyOpacity(selection, 0.4, () => undoCount++));
        Assert.Equal(1, undoCount);

        // Stroke width 0 disables stroke on shape/polygon but clamps path to 1.
        Assert.True(SelectionPropertyService.ApplyStrokeWidth(selection, 0, () => undoCount++));
        Assert.Equal(2, undoCount);
        Assert.Equal(0, shape.StrokeWidth);
        Assert.False(shape.IsStroked);
        Assert.Equal(0, polygon.StrokeWidth);
        Assert.False(polygon.IsStroked);
        Assert.Equal(1, path.StrokeWidth);
    }

    [Fact]
    public void ApplyTextAndPolygonBatchProperties_UpdatesAllObjects()
    {
        var t1 = new TextObject { FontSize = 20, Italic = false, Align = TextAlign.Left };
        var t2 = new TextObject { FontSize = 32, Italic = true, Align = TextAlign.Right };
        SceneObject[] texts = [t1, t2];

        Assert.True(SelectionPropertyService.ApplyFontSize(texts, 40));
        Assert.True(SelectionPropertyService.ApplyItalic(texts, true));
        Assert.True(SelectionPropertyService.ApplyTextAlign(texts, TextAlign.Center));
        Assert.All(texts.Cast<TextObject>(), t =>
        {
            Assert.Equal(40, t.FontSize);
            Assert.True(t.Italic);
            Assert.Equal(TextAlign.Center, t.Align);
        });

        Assert.True(SelectionPropertyService.ApplyFontSize(texts, 500));
        Assert.All(texts.Cast<TextObject>(), t => Assert.Equal(500, t.FontSize));
        Assert.False(SelectionPropertyService.ApplyFontSize(texts, 600));

        Assert.True(SelectionPropertyService.ApplyFontWeight(texts, 700));
        var boldSummary = SelectionPropertyService.Summarize(texts);
        Assert.False(boldSummary.Bold.IsMixed);
        Assert.True(boldSummary.Bold.Value);
        Assert.All(texts.Cast<TextObject>(), t => Assert.True(t.Bold));

        t2.FontWeight = 900;
        var heavyBoldSummary = SelectionPropertyService.Summarize(texts);
        Assert.True(heavyBoldSummary.FontWeight.IsMixed);
        Assert.False(heavyBoldSummary.Bold.IsMixed);
        Assert.True(heavyBoldSummary.Bold.Value);

        Assert.True(SelectionPropertyService.ApplyFontWeight(texts, 400));
        var normalSummary = SelectionPropertyService.Summarize(texts);
        Assert.False(normalSummary.Bold.IsMixed);
        Assert.False(normalSummary.Bold.Value);
        Assert.All(texts.Cast<TextObject>(), t => Assert.False(t.Bold));

        var p1 = new PolygonObject
        {
            Smoothness = 0.2,
            Vertices = [new PolygonVertex { IsSmooth = false }, new PolygonVertex { IsSmooth = true }],
        };
        var p2 = new PolygonObject
        {
            Smoothness = 0.8,
            Vertices = [new PolygonVertex { IsSmooth = false }],
        };
        SceneObject[] polygons = [p1, p2];

        Assert.True(SelectionPropertyService.ApplyPolygonSmoothness(polygons, 0.6));
        Assert.True(SelectionPropertyService.ApplyPolygonVerticesSmooth(polygons, true));
        Assert.All(polygons.Cast<PolygonObject>(), p =>
        {
            Assert.Equal(0.6, p.Smoothness, 4);
            Assert.All(p.Vertices, v => Assert.True(v.IsSmooth));
        });
    }

    [Fact]
    public void Summarize_PolygonSmoothVerticesFlag_ReflectsPresenceOfCurve()
    {
        var straightPolygon = new PolygonObject
        {
            Smoothness = 0.5,
            Vertices =
            [
                new PolygonVertex(0, 0, isSmooth: false),
                new PolygonVertex(1, 0, isSmooth: false),
                new PolygonVertex(0.5, 1, isSmooth: false),
            ],
        };

        var curvedPolygon = new PolygonObject
        {
            Smoothness = 0.7,
            Vertices =
            [
                new PolygonVertex(0, 0, isSmooth: false),
                new PolygonVertex(1, 0, isSmooth: true),
                new PolygonVertex(0.5, 1, isSmooth: false),
            ],
        };

        var straightSummary = SelectionPropertyService.Summarize([straightPolygon]);
        Assert.True(straightSummary.HasCommonPolygon);
        Assert.False(straightSummary.HasSmoothPolygonVertices);

        var curvedSummary = SelectionPropertyService.Summarize([curvedPolygon]);
        Assert.True(curvedSummary.HasCommonPolygon);
        Assert.True(curvedSummary.HasSmoothPolygonVertices);

        var mixedSummary = SelectionPropertyService.Summarize([straightPolygon, curvedPolygon]);
        Assert.True(mixedSummary.HasCommonPolygon);
        Assert.True(mixedSummary.HasSmoothPolygonVertices);
        Assert.True(mixedSummary.PolygonSmoothness.IsMixed);
    }
}

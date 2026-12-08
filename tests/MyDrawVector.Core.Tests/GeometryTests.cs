using MyDrawVector.Core.Export;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using Xunit;

namespace MyDrawVector.Core.Tests;

public sealed class GeometryTests
{
    [Fact]
    public void WorldLocalRoundTrip_WithRotationAndFlip()
    {
        var transform = new ObjectTransform
        {
            CenterX = 300,
            CenterY = 200,
            Width = 240,
            Height = 120,
            Rotation = 37,
            FlipH = true,
            FlipV = false,
        };

        var local = new PointD(12, 34);
        var world = transform.LocalToWorld(local);
        var roundTrip = transform.WorldToLocal(world);

        Assert.Equal(local.X, roundTrip.X, 4);
        Assert.Equal(local.Y, roundTrip.Y, 4);
    }

    [Fact]
    public void Corners_BoundsAccountForRotation()
    {
        var transform = new ObjectTransform
        {
            CenterX = 0,
            CenterY = 0,
            Width = 200,
            Height = 100,
            Rotation = 90,
        };

        var bounds = transform.GetBounds();

        Assert.Equal(-50, bounds.X, 3);
        Assert.Equal(-100, bounds.Y, 3);
        Assert.Equal(100, bounds.Width, 3);
        Assert.Equal(200, bounds.Height, 3);
    }

    [Fact]
    public void EllipseHitTest_RespectsShape()
    {
        var ellipse = new ShapeObject
        {
            Kind = ShapeKind.Ellipse,
            Transform = new ObjectTransform
            {
                CenterX = 0,
                CenterY = 0,
                Width = 200,
                Height = 100,
            },
        };

        Assert.True(ellipse.HitTest(new PointD(0, 0)));
        Assert.False(ellipse.HitTest(new PointD(99, 49)));
    }

    [Theory]
    [InlineData(ShapeKind.Line)]
    [InlineData(ShapeKind.Arrow)]
    public void LineAndArrowHitTest_UseBoundingBox(ShapeKind kind)
    {
        var line = new ShapeObject
        {
            Kind = kind,
            Transform = new ObjectTransform
            {
                CenterX = 100,
                CenterY = 100,
                Width = 200,
                Height = 200,
            },
            StrokeWidth = 2,
        };

        Assert.True(line.HitTest(new PointD(100, 100)));
        Assert.True(line.HitTest(new PointD(10, 190)));
        Assert.False(line.HitTest(new PointD(-1, 100)));
    }

    [Fact]
    public void FlipChangesLocalAxisDirection()
    {
        var transform = new ObjectTransform
        {
            CenterX = 0,
            CenterY = 0,
            Width = 100,
            Height = 100,
            FlipH = true,
        };

        var left = transform.LocalToWorld(new PointD(0, 50));
        var right = transform.LocalToWorld(new PointD(100, 50));

        Assert.True(left.X > right.X);
    }

    [Theory]
    [InlineData(9, 20, 0)]
    [InlineData(11, 20, 20)]
    [InlineData(31, 20, 40)]
    [InlineData(-11, 20, -20)]
    public void GridSnap_RoundsToNearestMultiple(double value, double grid, double expected)
    {
        Assert.Equal(expected, GridSnap.Snap(value, grid), 4);
    }

    [Fact]
    public void GridSnap_ReturnsInputForInvalidGrid()
    {
        Assert.Equal(37.5, GridSnap.Snap(37.5, 0), 4);
    }

    [Theory]
    [InlineData(12, 20, 8, 20)]
    [InlineData(18, 20, 8, 20)]
    [InlineData(35, 20, 8, 40)]
    [InlineData(9, 20, 8, 9)]
    [InlineData(31, 20, 8, 31)]
    [InlineData(20, 20, 0, 20)]
    [InlineData(21, 20, 0, 21)]
    public void GridSnap_RespectsThreshold(double value, double grid, double threshold, double expected)
    {
        Assert.Equal(expected, GridSnap.Snap(value, grid, threshold), 4);
    }

    [Theory]
    [InlineData(ShapeKind.Triangle)]
    [InlineData(ShapeKind.Diamond)]
    [InlineData(ShapeKind.Pentagon)]
    [InlineData(ShapeKind.Hexagon)]
    [InlineData(ShapeKind.Star)]
    [InlineData(ShapeKind.SpeechBubble)]
    public void BuildShapePoints_FillsAndCentersWithinTransformBounds(ShapeKind kind)
    {
        var shape = new ShapeObject
        {
            Kind = kind,
            Transform = new ObjectTransform
            {
                CenterX = 100,
                CenterY = 100,
                Width = 160,
                Height = 120,
            },
        };

        var points = ExportGeometry.BuildShapePoints(shape);

        Assert.NotEmpty(points);
        Assert.Equal(0, points.Min(p => p.X), 4);
        Assert.Equal(160, points.Max(p => p.X), 4);
        Assert.Equal(0, points.Min(p => p.Y), 4);
        Assert.Equal(120, points.Max(p => p.Y), 4);
    }

    [Fact]
    public void WorldBounds_RotatedEllipse_MatchesExactVisualExtents()
    {
        var ellipse = new ShapeObject
        {
            Kind = ShapeKind.Ellipse,
            Transform = new ObjectTransform
            {
                CenterX = 200,
                CenterY = 150,
                Width = 100,
                Height = 100,
                Rotation = 45,
            },
        };

        var bounds = ellipse.WorldBounds;

        Assert.Equal(150, bounds.X, 3);
        Assert.Equal(100, bounds.Y, 3);
        Assert.Equal(100, bounds.Width, 3);
        Assert.Equal(100, bounds.Height, 3);
    }

    [Fact]
    public void WorldBounds_RotatedRightTrianglePolygon_IgnoresEmptyTransformCorner()
    {
        var polygon = new PolygonObject
        {
            Vertices =
            [
                new PolygonVertex { X = 0, Y = 0 },
                new PolygonVertex { X = 1, Y = 0 },
                new PolygonVertex { X = 0, Y = 1 },
            ],
            Transform = new ObjectTransform
            {
                CenterX = 100,
                CenterY = 100,
                Width = 100,
                Height = 100,
                Rotation = 45,
            },
        };

        var bounds = polygon.WorldBounds;
        var expectedTop = 100 - (50 * Math.Sqrt(2));

        Assert.Equal(100, bounds.CenterX, 3);
        Assert.Equal(expectedTop, bounds.Y, 3);
        Assert.Equal(100, bounds.Bottom, 3);
        Assert.True(bounds.Height < polygon.Transform.GetBounds().Height - 40);
    }

    [Theory]
    [InlineData(ShapeKind.Line)]
    [InlineData(ShapeKind.Arrow)]
    public void HorizontalAndVerticalLine_HitTestAndGeometryWork(ShapeKind kind)
    {
        var horizontal = new ShapeObject
        {
            Kind = kind,
            Transform = new ObjectTransform
            {
                CenterX = 150,
                CenterY = 100,
                Width = 200,
                Height = 0,
            },
            StrokeWidth = 2,
        };

        var horizontalPoints = ExportGeometry.BuildLinePoints(horizontal);
        Assert.Equal(0, horizontalPoints[0].Y, 4);
        Assert.Equal(0, horizontalPoints[1].Y, 4);
        Assert.Equal(200, horizontalPoints[1].X, 4);
        Assert.True(horizontal.HitTest(new PointD(150, 100)));
        Assert.True(horizontal.HitTest(new PointD(150, 106)));
        Assert.False(horizontal.HitTest(new PointD(150, 120)));

        var vertical = new ShapeObject
        {
            Kind = kind,
            Transform = new ObjectTransform
            {
                CenterX = 100,
                CenterY = 150,
                Width = 0,
                Height = 200,
            },
            StrokeWidth = 2,
        };

        var verticalPoints = ExportGeometry.BuildLinePoints(vertical);
        Assert.Equal(0, verticalPoints[0].X, 4);
        Assert.Equal(0, verticalPoints[1].X, 4);
        Assert.Equal(200, verticalPoints[1].Y, 4);
        Assert.True(vertical.HitTest(new PointD(100, 150)));
        Assert.True(vertical.HitTest(new PointD(106, 150)));
        Assert.False(vertical.HitTest(new PointD(120, 150)));
    }

    [Fact]
    public void ExportTextLayout_FitFontSize_FindsLargestFittingFontAndClamps()
    {
        var text = new TextObject
        {
            Text = "文字測試",
            FontFamily = "Microsoft JhengHei",
            FontSize = 32,
            LineSpacing = 1.2,
            Transform = new ObjectTransform { Width = 320, Height = 90 },
        };

        var mediumFit = ExportTextLayout.FitFontSize(text, 320, 90);
        var largerFit = ExportTextLayout.FitFontSize(text, 640, 180);
        var narrowerFit = ExportTextLayout.FitFontSize(text, 120, 90);
        var tinyFit = ExportTextLayout.FitFontSize(text, 8, 8);
        var hugeFit = ExportTextLayout.FitFontSize(text, 5000, 1200);

        Assert.Equal(500, TextObject.MaxFontSize);
        Assert.InRange(mediumFit, TextObject.MinFontSize, TextObject.MaxFontSize);
        Assert.True(largerFit > mediumFit);
        Assert.True(narrowerFit < mediumFit);
        Assert.Equal(TextObject.MinFontSize, tinyFit);
        Assert.Equal(TextObject.MaxFontSize, hugeFit);

        // Verify the fitted font size actually lays out within the target height.
        text.Transform.Width = 120;
        text.Transform.Height = 90;
        text.FontSize = narrowerFit;
        var layout = ExportTextLayout.Build(text);
        Assert.True(layout.Lines.Count * layout.LineHeight <= text.Transform.Height + 0.5);
    }

    [Fact]
    public void ExportTextLayout_FitFontSize_HandlesMultiLineAndHeightLimit()
    {
        var text = new TextObject
        {
            Text = "第一行\n第二行\n第三行",
            FontFamily = "Microsoft JhengHei",
            FontSize = 32,
            LineSpacing = 1.2,
        };

        var fitted = ExportTextLayout.FitFontSize(text, 400, 120);
        Assert.InRange(fitted, TextObject.MinFontSize, 40);

        text.Transform.Width = 400;
        text.Transform.Height = 120;
        text.FontSize = fitted;
        var layout = ExportTextLayout.Build(text);
        Assert.Equal(3, layout.Lines.Count);
        Assert.True(layout.Lines.Count * layout.LineHeight <= 120.5);
    }

    [Fact]
    public void ExportTextLayout_Build_VerticallyCentersTextWithinTallerBox()
    {
        var text = new TextObject
        {
            Text = "文字",
            FontFamily = "Microsoft JhengHei",
            FontSize = 32,
            LineSpacing = 1.2,
            Transform = new ObjectTransform { Width = 320, Height = 120 },
        };

        var layout = ExportTextLayout.Build(text);
        Assert.Single(layout.Lines);
        Assert.True(layout.TopOffset > 20);

        var tightHeight = ExportTextLayout.MeasureContentHeight(text);
        Assert.InRange(tightHeight, 40, 65);

        text.Text = "第一行\n第二行";
        var multiLineHeight = ExportTextLayout.MeasureContentHeight(text);
        Assert.True(multiLineHeight > tightHeight);

        var mingLiu = new TextObject
        {
            Text = "文字",
            FontFamily = "細明體",
            FontSize = 100,
            LineSpacing = 1.2,
            Transform = new ObjectTransform { Width = 320, Height = 120 },
        };
        var mingLiuLayout = ExportTextLayout.GetCanvasLayout(mingLiu);
        Assert.False(mingLiuLayout.IsMultiLine);
        Assert.True(mingLiuLayout.TopOffset > 10);

        var kai = new TextObject
        {
            Text = "文字",
            FontFamily = "標楷體",
            FontSize = 100,
            LineSpacing = 1.2,
            Transform = new ObjectTransform { Width = 320, Height = 120 },
        };
        var kaiLayout = ExportTextLayout.GetCanvasLayout(kai);
        Assert.True(kaiLayout.TopOffset > 0);

        var jhengHei = new TextObject
        {
            Text = "文字",
            FontFamily = "Microsoft JhengHei",
            FontSize = 100,
            LineSpacing = 1.2,
            Transform = new ObjectTransform { Width = 320, Height = 120 },
        };
        var jhengHeiLayout = ExportTextLayout.GetCanvasLayout(jhengHei);
        Assert.False(jhengHeiLayout.IsMultiLine);
        Assert.True(jhengHeiLayout.TopOffset < 0);
    }
}

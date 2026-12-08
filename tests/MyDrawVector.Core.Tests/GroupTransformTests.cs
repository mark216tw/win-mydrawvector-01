using MyDrawVector.Core.Export;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using Xunit;

namespace MyDrawVector.Core.Tests;

public sealed class GroupTransformTests
{
    [Fact]
    public void RotateAround_OrbitsCenterAndAddsRotation()
    {
        var transform = new ObjectTransform
        {
            CenterX = 100,
            CenterY = 50,
            Rotation = 20,
        };

        transform.RotateAround(new PointD(50, 50), 90);

        Assert.Equal(50, transform.CenterX, 4);
        Assert.Equal(100, transform.CenterY, 4);
        Assert.Equal(110, transform.Rotation, 4);
    }

    [Fact]
    public void RotateAround_NormalizesRotation()
    {
        var transform = new ObjectTransform
        {
            CenterX = 0,
            CenterY = 0,
            Rotation = 350,
        };

        transform.RotateAround(new PointD(0, 0), 20);

        Assert.Equal(10, transform.Rotation, 4);
    }

    [Fact]
    public void ScaleAround_KeepsAnchorFixedAndScalesSize()
    {
        var transform = new ObjectTransform
        {
            CenterX = 30,
            CenterY = 40,
            Width = 100,
            Height = 50,
        };

        transform.ScaleAround(new PointD(10, 20), 2, 3);

        Assert.Equal(50, transform.CenterX, 4);
        Assert.Equal(80, transform.CenterY, 4);
        Assert.Equal(200, transform.Width, 4);
        Assert.Equal(150, transform.Height, 4);
    }

    [Fact]
    public void RotateAroundGroupCenter_KeepsCenterAndRelativeDistance()
    {
        var first = new ObjectTransform { CenterX = 20, CenterY = 40 };
        var second = new ObjectTransform { CenterX = 80, CenterY = 60 };
        var pivot = new PointD(50, 50);

        first.RotateAround(pivot, 90);
        second.RotateAround(pivot, 90);

        Assert.Equal(50, (first.CenterX + second.CenterX) / 2, 4);
        Assert.Equal(50, (first.CenterY + second.CenterY) / 2, 4);
        var distance = Math.Sqrt(
            Math.Pow(second.CenterX - first.CenterX, 2) +
            Math.Pow(second.CenterY - first.CenterY, 2));
        Assert.Equal(Math.Sqrt(3600 + 400), distance, 4);
    }

    [Fact]
    public void FlipHorizontalAround_MirrorsWorldCornersAcrossPivotX()
    {
        var transform = new ObjectTransform
        {
            CenterX = 120,
            CenterY = 80,
            Width = 40,
            Height = 20,
            Rotation = 30,
        };
        const double pivotX = 100;
        var before = transform.GetWorldCorners();

        transform.FlipHorizontalAround(pivotX);
        var after = transform.GetWorldCorners();

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal((2 * pivotX) - before[i].X, after[i].X, 1e-3);
            Assert.Equal(before[i].Y, after[i].Y, 1e-3);
        }
    }

    [Fact]
    public void FlipVerticalAround_MirrorsWorldCornersAcrossPivotY()
    {
        var transform = new ObjectTransform
        {
            CenterX = 120,
            CenterY = 80,
            Width = 40,
            Height = 20,
            Rotation = 35,
        };
        const double pivotY = 50;
        var before = transform.GetWorldCorners();

        transform.FlipVerticalAround(pivotY);
        var after = transform.GetWorldCorners();

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(before[i].X, after[i].X, 1e-3);
            Assert.Equal((2 * pivotY) - before[i].Y, after[i].Y, 1e-3);
        }
    }

    [Fact]
    public void GroupScaleSession_NonUniformScaleWithRotatedPolygons_KeepsSnappedVerticesJoined()
    {
        var first = CreatePolygon(
            rotation: 35,
            flipH: true,
            new PointD(100, 100),
            new PointD(220, 110),
            new PointD(180, 210));
        var second = CreatePolygon(
            rotation: 120,
            flipH: false,
            new PointD(220, 110),
            new PointD(310, 160),
            new PointD(180, 210));
        first.Vertices[1].JointId = "joint-top";
        second.Vertices[0].JointId = "joint-top";
        first.Vertices[2].JointId = "joint-bottom";
        second.Vertices[2].JointId = "joint-bottom";

        var session = GroupScaleSession.Create([first, second]);
        session.Apply(new PointD(100, 100), scaleX: 2.4, scaleY: 0.65, minObjectSize: 8);

        var firstWorld = PolygonGeometry.GetWorldVertices(first);
        var secondWorld = PolygonGeometry.GetWorldVertices(second);
        Assert.Equal(firstWorld[1].X, secondWorld[0].X, 1e-3);
        Assert.Equal(firstWorld[1].Y, secondWorld[0].Y, 1e-3);
        Assert.Equal(firstWorld[2].X, secondWorld[2].X, 1e-3);
        Assert.Equal(firstWorld[2].Y, secondWorld[2].Y, 1e-3);
        Assert.Equal("joint-top", first.Vertices[1].JointId);
        Assert.Equal("joint-top", second.Vertices[0].JointId);
        Assert.Equal("joint-bottom", first.Vertices[2].JointId);
        Assert.Equal("joint-bottom", second.Vertices[2].JointId);
    }

    [Fact]
    public void GroupScaleSession_ShrinkWithSmallPolygon_KeepsSnappedVerticesJoined()
    {
        var large = CreatePolygon(
            rotation: 0,
            flipH: false,
            new PointD(0, 0),
            new PointD(200, 0),
            new PointD(200, 200),
            new PointD(0, 200));
        var small = CreatePolygon(
            rotation: 25,
            flipH: false,
            new PointD(180, 180),
            new PointD(200, 180),
            new PointD(200, 200));
        large.Vertices[2].JointId = "corner";
        small.Vertices[2].JointId = "corner";

        var session = GroupScaleSession.Create([large, small]);
        session.Apply(new PointD(0, 0), scaleX: 0.1, scaleY: 0.1, minObjectSize: 8, lockAspect: true);

        var largeWorld = PolygonGeometry.GetWorldVertices(large);
        var smallWorld = PolygonGeometry.GetWorldVertices(small);
        Assert.Equal(20, largeWorld[2].X, 1e-3);
        Assert.Equal(20, largeWorld[2].Y, 1e-3);
        Assert.Equal(largeWorld[2].X, smallWorld[2].X, 1e-3);
        Assert.Equal(largeWorld[2].Y, smallWorld[2].Y, 1e-3);
    }

    [Fact]
    public void GroupScaleSession_MixedSmallShapeAndPolygon_ClampsWholeGroupUniformly()
    {
        var shape = new ShapeObject
        {
            Kind = ShapeKind.Rectangle,
            Transform = new ObjectTransform
            {
                CenterX = 10,
                CenterY = 10,
                Width = 20,
                Height = 20,
            },
        };
        var polygon = CreatePolygon(
            rotation: 0,
            flipH: false,
            new PointD(20, 20),
            new PointD(120, 20),
            new PointD(70, 120));

        var session = GroupScaleSession.Create([shape, polygon]);
        session.Apply(new PointD(0, 0), scaleX: 0.1, scaleY: 0.1, minObjectSize: 8, lockAspect: true);

        Assert.Equal(8, shape.Transform.Width, 1e-3);
        Assert.Equal(8, shape.Transform.Height, 1e-3);
        var shapeBottomRight = shape.Transform.LocalToWorld(new PointD(shape.Transform.Width, shape.Transform.Height));
        var polygonCorner = PolygonGeometry.GetWorldVertices(polygon)[0];
        Assert.Equal(shapeBottomRight.X, polygonCorner.X, 1e-3);
        Assert.Equal(shapeBottomRight.Y, polygonCorner.Y, 1e-3);
    }

    [Fact]
    public void GroupScaleSession_ScalesTextObjectFontSize()
    {
        var rect = new ShapeObject
        {
            Kind = ShapeKind.Rectangle,
            Transform = new ObjectTransform { CenterX = 100, CenterY = 100, Width = 100, Height = 60 },
        };
        var text = new TextObject
        {
            FontSize = 32,
            Transform = new ObjectTransform { CenterX = 200, CenterY = 100, Width = 200, Height = 80 },
        };

        var session = GroupScaleSession.Create([rect, text]);
        session.Apply(new PointD(50, 70), scaleX: 1.5, scaleY: 1.5, minObjectSize: 8);

        var expected = ExportTextLayout.FitFontSize(text, 300, 120);
        Assert.Equal(expected, text.FontSize, 1e-3);
        Assert.True(text.FontSize > 32);
        Assert.Equal(300, text.Transform.Width, 1e-3);
        Assert.Equal(120, text.Transform.Height, 1e-3);
    }

    private static PolygonObject CreatePolygon(double rotation, bool flipH, params PointD[] worldPoints)
    {
        var polygon = new PolygonObject
        {
            Transform = new ObjectTransform
            {
                Rotation = rotation,
                FlipH = flipH,
            },
        };
        var smoothFlags = Enumerable.Repeat(false, worldPoints.Length).ToList();
        PolygonGeometry.ApplyWorldVertices(polygon, worldPoints, smoothFlags);
        return polygon;
    }
}

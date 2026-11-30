using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using Xunit;

namespace MyDrawVector.Core.Tests;

public sealed class EdgeSnapTests
{
    [Fact]
    public void FindNearestEdge_ReturnsClosestPointOnEdge()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));

        var target = EdgeSnapService.FindNearestEdge(document, new PointD(50, 8), 12);

        Assert.NotNull(target);
        Assert.Same(polygon, target.Value.Polygon);
        Assert.Equal(0, target.Value.EdgeIndex);
        AssertClose(new PointD(50, 0), target.Value.WorldPoint);
        AssertClose(new PointD(0, 8), new PointD(0, target.Value.Distance));
    }

    [Fact]
    public void FindNearestEdge_HonorsToleranceAndExclusions()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));

        Assert.Null(EdgeSnapService.FindNearestEdge(document, new PointD(50, 20), 10));
        Assert.Null(EdgeSnapService.FindNearestEdge(
            document,
            new PointD(50, 2),
            10,
            new HashSet<PolygonObject> { polygon }));
    }

    [Fact]
    public void FindNearestEdge_SkipsLockedLayer()
    {
        var document = Document.CreateDefault();
        AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        document.Layers[0].IsLocked = true;

        Assert.Null(EdgeSnapService.FindNearestEdge(document, new PointD(50, 2), 10));
    }

    [Fact]
    public void FindNearestEdge_WorksWithRotatedPolygon()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        polygon.Transform.Rotation = 90;

        var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
        var edgeMidpoint = new PointD(
            (worldVertices[0].X + worldVertices[1].X) / 2,
            (worldVertices[0].Y + worldVertices[1].Y) / 2);

        var target = EdgeSnapService.FindNearestEdge(
            document,
            new PointD(edgeMidpoint.X + 2, edgeMidpoint.Y + 2),
            6);

        Assert.NotNull(target);
        Assert.Same(polygon, target.Value.Polygon);
        Assert.Equal(0, target.Value.EdgeIndex);
    }

    [Fact]
    public void InsertVertexOnEdge_AddsVertexWithoutMovingOtherVertices()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));

        var index = EdgeSnapService.InsertVertexOnEdge(polygon, new PointD(50, 0), "joint");

        Assert.Equal(1, index);
        Assert.Equal(4, polygon.Vertices.Count);
        Assert.Equal("joint", polygon.Vertices[1].JointId);

        var world = PolygonGeometry.GetWorldVertices(polygon);
        AssertClose(new PointD(0, 0), world[0]);
        AssertClose(new PointD(50, 0), world[1]);
        AssertClose(new PointD(100, 0), world[2]);
        AssertClose(new PointD(50, 100), world[3]);
    }

    [Fact]
    public void InsertVertexOnEdge_CanInsertMultipleTimesOnSamePolygon()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));

        var first = EdgeSnapService.InsertVertexOnEdge(polygon, new PointD(25, 0), "a");
        var second = EdgeSnapService.InsertVertexOnEdge(polygon, new PointD(75, 0), "b");

        Assert.Equal(1, first);
        Assert.Equal(2, second);
        Assert.Equal(5, polygon.Vertices.Count);

        var world = PolygonGeometry.GetWorldVertices(polygon);
        AssertClose(new PointD(25, 0), world[1]);
        AssertClose(new PointD(75, 0), world[2]);
        AssertClose(new PointD(100, 0), world[3]);
    }

    [Fact]
    public void WeldVertexToEdge_CreatesSharedJointAndMovesTogether()
    {
        var document = Document.CreateDefault();
        var source = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var targetPolygon = AddPolygon(
            document,
            new PointD(200, 0),
            new PointD(300, 0),
            new PointD(250, 100));

        var edge = EdgeSnapService.FindNearestEdge(document, new PointD(250, 0), 2);
        Assert.NotNull(edge);
        Assert.Same(targetPolygon, edge.Value.Polygon);

        var jointId = EdgeSnapService.WeldVertexToEdge(document, source, 2, edge.Value);

        Assert.NotNull(jointId);
        Assert.Equal(jointId, source.Vertices[2].JointId);
        Assert.Equal(4, targetPolygon.Vertices.Count);
        Assert.Equal(jointId, targetPolygon.Vertices[1].JointId);

        AssertClose(new PointD(250, 0), PolygonGeometry.GetWorldVertices(source)[2]);
        AssertClose(new PointD(250, 0), PolygonGeometry.GetWorldVertices(targetPolygon)[1]);

        var members = VertexJointService.CollectJointMembers(document, source, 2);
        Assert.Equal(2, members.Count);
        VertexJointService.MoveMembers(
            VertexJointService.CreateSnapshots(members),
            new PointD(260, 10));

        AssertClose(new PointD(260, 10), PolygonGeometry.GetWorldVertices(source)[2]);
        AssertClose(new PointD(260, 10), PolygonGeometry.GetWorldVertices(targetPolygon)[1]);
    }

    [Fact]
    public void MoveSnapSession_ComputesTranslationToEdge()
    {
        var document = Document.CreateDefault();
        var moving = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var targetPolygon = AddPolygon(
            document,
            new PointD(300, 0),
            new PointD(400, 0),
            new PointD(350, 100));

        var session = MoveSnapSession.Create(document, [moving]);
        Assert.NotNull(session);
        Assert.Contains(targetPolygon, session.TargetPolygons);

        var found = session.TrySnap(190, 0, 12, out var snappedPoint, out var offset);

        Assert.True(found);
        AssertClose(new PointD(300, 0), snappedPoint);
        Assert.True(Math.Abs(offset.X - 10) <= 1e-2);
        Assert.True(Math.Abs(offset.Y) <= 1e-2);
    }

    [Fact]
    public void MoveSnapSession_ExcludesMovedPolygon()
    {
        var document = Document.CreateDefault();
        var moving = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));

        var session = MoveSnapSession.Create(document, [moving]);

        Assert.Null(session);
    }

    private static PolygonObject AddPolygon(Document document, params PointD[] worldPoints)
    {
        var polygon = new PolygonObject
        {
            LayerId = document.Layers[0].Id,
        };
        PolygonGeometry.ApplyWorldVertices(
            polygon,
            worldPoints,
            Enumerable.Repeat(false, worldPoints.Length).ToList());
        document.Objects.Add(polygon);
        return polygon;
    }

    private static void AssertClose(PointD expected, PointD actual, double tolerance = 1e-2)
    {
        Assert.True(
            Math.Abs(expected.X - actual.X) <= tolerance && Math.Abs(expected.Y - actual.Y) <= tolerance,
            $"Expected ({expected.X}, {expected.Y}) but got ({actual.X}, {actual.Y}).");
    }
}

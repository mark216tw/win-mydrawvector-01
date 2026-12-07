using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using MyDrawVector.Core.Serialization;
using Xunit;

namespace MyDrawVector.Core.Tests;

public sealed class VertexJointTests
{
    [Fact]
    public void PolygonVertex_SerializationRoundTrip_PreservesJointId()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        polygon.Vertices[1].JointId = "joint-1";

        var restored = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(document));
        var restoredPolygon = Assert.IsType<PolygonObject>(Assert.Single(restored.Objects));

        Assert.Equal("joint-1", restoredPolygon.Vertices[1].JointId);
        Assert.Null(restoredPolygon.Vertices[0].JointId);
    }

    [Fact]
    public void ApplyWorldVertices_PreservesJointIdsByIndex()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        polygon.Vertices[2].JointId = "joint-2";

        var worldPoints = PolygonGeometry.GetWorldVertices(polygon);
        PolygonGeometry.ApplyWorldVertices(
            polygon,
            worldPoints,
            [false, false, false]);

        Assert.Equal("joint-2", polygon.Vertices[2].JointId);
        Assert.Null(polygon.Vertices[0].JointId);
    }

    [Fact]
    public void FindNearestVertex_ReturnsClosestTargetAndHonorsExclusions()
    {
        var document = Document.CreateDefault();
        AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(300, 0),
            new PointD(400, 0),
            new PointD(350, 100));

        var target = VertexJointService.FindNearestVertex(
            document,
            new PointD(305, 4),
            10);

        Assert.NotNull(target);
        Assert.Same(second, target.Value.Polygon);
        Assert.Equal(0, target.Value.VertexIndex);

        var excluded = VertexJointService.FindNearestVertex(
            document,
            new PointD(305, 4),
            10,
            new HashSet<VertexRef> { new(second, 0) });
        Assert.Null(excluded);
    }

    [Fact]
    public void FindNearestVertex_SkipsLockedLayer()
    {
        var document = Document.CreateDefault();
        AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        document.Layers[0].IsLocked = true;

        var target = VertexJointService.FindNearestVertex(document, new PointD(2, 2), 10);

        Assert.Null(target);
    }

    [Fact]
    public void MoveMembers_UpdatesEveryJointMemberWithoutMovingOtherVertices()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));

        first.Vertices[1].JointId = "shared";
        second.Vertices[0].JointId = "shared";

        var members = VertexJointService.CollectJointMembers(document, first, 1);
        Assert.Equal(2, members.Count);

        var snapshots = VertexJointService.CreateSnapshots(members);
        VertexJointService.MoveMembers(snapshots, new PointD(140, 30));

        AssertClose(new PointD(140, 30), PolygonGeometry.GetWorldVertices(first)[1]);
        AssertClose(new PointD(140, 30), PolygonGeometry.GetWorldVertices(second)[0]);
        AssertClose(new PointD(0, 0), PolygonGeometry.GetWorldVertices(first)[0]);
        AssertClose(new PointD(50, 100), PolygonGeometry.GetWorldVertices(first)[2]);
        AssertClose(new PointD(200, 0), PolygonGeometry.GetWorldVertices(second)[1]);
        AssertClose(new PointD(150, 100), PolygonGeometry.GetWorldVertices(second)[2]);
    }

    [Fact]
    public void MoveMember_MovesOnlySelectedVertexAndLeavesPartners()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        first.Vertices[1].JointId = "shared";
        second.Vertices[0].JointId = "shared";

        var members = VertexJointService.CollectJointMembers(document, first, 1);
        var snapshots = VertexJointService.CreateSnapshots(members);
        var firstSnapshot = snapshots.Single(snapshot => ReferenceEquals(snapshot.Polygon, first));
        firstSnapshot.JointIds[1] = null;

        VertexJointService.MoveMember(firstSnapshot, 1, new PointD(140, 30));

        AssertClose(new PointD(140, 30), PolygonGeometry.GetWorldVertices(first)[1]);
        AssertClose(new PointD(0, 0), PolygonGeometry.GetWorldVertices(first)[0]);
        AssertClose(new PointD(50, 100), PolygonGeometry.GetWorldVertices(first)[2]);
        AssertClose(new PointD(100, 0), PolygonGeometry.GetWorldVertices(second)[0]);
    }

    [Fact]
    public void Weld_MergesExistingJointGroups()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        var third = AddPolygon(
            document,
            new PointD(300, 0),
            new PointD(400, 0),
            new PointD(350, 100));

        first.Vertices[1].JointId = "left";
        second.Vertices[0].JointId = "left";
        third.Vertices[0].JointId = "right";

        var jointId = VertexJointService.Weld(
            document,
            new VertexRef(first, 1),
            new VertexRef(third, 0),
            new PointD(320, 10));

        Assert.Equal(jointId, first.Vertices[1].JointId);
        Assert.Equal(jointId, second.Vertices[0].JointId);
        Assert.Equal(jointId, third.Vertices[0].JointId);
        AssertClose(new PointD(320, 10), PolygonGeometry.GetWorldVertices(first)[1]);
        AssertClose(new PointD(320, 10), PolygonGeometry.GetWorldVertices(second)[0]);
        AssertClose(new PointD(320, 10), PolygonGeometry.GetWorldVertices(third)[0]);
    }

    [Fact]
    public void BreakJoints_ClearsEveryJointId()
    {
        var document = Document.CreateDefault();
        var polygon = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        polygon.Vertices[0].JointId = "a";
        polygon.Vertices[2].JointId = "b";

        Assert.True(VertexJointService.BreakJoints(polygon));
        Assert.All(polygon.Vertices, vertex => Assert.Null(vertex.JointId));
        Assert.False(VertexJointService.BreakJoints(polygon));
    }

    [Fact]
    public void TranslateJointPartners_MovesPartnerJointVertexOnly()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        first.Vertices[1].JointId = "shared";
        second.Vertices[0].JointId = "shared";

        first.Transform.CenterX += 40;
        var changed = VertexJointService.TranslateJointPartners(document, [first]);

        Assert.Single(changed);
        Assert.Same(second, changed[0]);
        AssertClose(new PointD(140, 0), PolygonGeometry.GetWorldVertices(second)[0]);
        AssertClose(new PointD(200, 0), PolygonGeometry.GetWorldVertices(second)[1]);
        AssertClose(new PointD(150, 100), PolygonGeometry.GetWorldVertices(second)[2]);
    }

    [Fact]
    public void JointTranslationSession_AppliesAbsoluteDeltaWithoutAccumulation()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        first.Vertices[1].JointId = "shared";
        second.Vertices[0].JointId = "shared";

        var session = JointTranslationSession.Create(document, [first]);
        Assert.NotNull(session);

        session.Apply(10, 5);
        AssertClose(new PointD(110, 5), PolygonGeometry.GetWorldVertices(second)[0]);

        session.Apply(25, 8);
        AssertClose(new PointD(125, 8), PolygonGeometry.GetWorldVertices(second)[0]);
        AssertClose(new PointD(200, 0), PolygonGeometry.GetWorldVertices(second)[1]);
        AssertClose(new PointD(150, 100), PolygonGeometry.GetWorldVertices(second)[2]);
    }

    [Fact]
    public void JointIdMap_RemapsClonesConsistently()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        first.Vertices[1].JointId = "old";
        second.Vertices[0].JointId = "old";

        var map = VertexJointService.CreateJointIdMap([first, second]);
        Assert.Single(map);
        Assert.NotEqual("old", map["old"]);

        VertexJointService.ApplyJointIdMap([first, second], map);

        Assert.Equal(map["old"], first.Vertices[1].JointId);
        Assert.Equal(map["old"], second.Vertices[0].JointId);
    }

    [Fact]
    public void BreakExternalJoints_PreservesInternalJointsAndBreaksExternalOnly()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        var outside = AddPolygon(
            document,
            new PointD(200, 0),
            new PointD(300, 0),
            new PointD(250, 100));
        first.Vertices[1].JointId = "internal";
        second.Vertices[0].JointId = "internal";
        second.Vertices[1].JointId = "external";
        outside.Vertices[0].JointId = "external";

        Assert.True(VertexJointService.BreakExternalJoints(document, [first, second]));
        Assert.Equal("internal", first.Vertices[1].JointId);
        Assert.Equal("internal", second.Vertices[0].JointId);
        Assert.Null(second.Vertices[1].JointId);
        Assert.Equal("external", outside.Vertices[0].JointId);
        Assert.False(VertexJointService.BreakExternalJoints(document, [first, second]));
    }

    [Fact]
    public void BreakExternalJoints_ThreeWayJoint_KeepsInternalPairWeldedWithNewId()
    {
        var document = Document.CreateDefault();
        var first = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var second = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        var outside = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(120, -80),
            new PointD(80, -80));
        first.Vertices[1].JointId = "shared";
        second.Vertices[0].JointId = "shared";
        outside.Vertices[0].JointId = "shared";

        Assert.True(VertexJointService.BreakExternalJoints(document, [first, second]));
        Assert.NotNull(first.Vertices[1].JointId);
        Assert.Equal(first.Vertices[1].JointId, second.Vertices[0].JointId);
        Assert.NotEqual("shared", first.Vertices[1].JointId);
        Assert.Equal("shared", outside.Vertices[0].JointId);
    }

    [Fact]
    public void JointTranslationSession_ExcludesUnrelatedPolygonsFromAffectedPartners()
    {
        var document = Document.CreateDefault();
        var moved = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var partner = AddPolygon(
            document,
            new PointD(100, 0),
            new PointD(200, 0),
            new PointD(150, 100));
        var unrelated = AddPolygon(
            document,
            new PointD(300, 0),
            new PointD(400, 0),
            new PointD(350, 100));
        moved.Vertices[1].JointId = "shared";
        partner.Vertices[0].JointId = "shared";

        var session = JointTranslationSession.Create(document, [moved]);
        Assert.NotNull(session);
        Assert.Single(session.AffectedPolygons);
        Assert.Same(partner, session.AffectedPolygons[0]);

        var moveSnap = MoveSnapSession.Create(document, [moved], session.AffectedPolygons);
        Assert.NotNull(moveSnap);
        Assert.Single(moveSnap.TargetPolygons);
        Assert.Same(unrelated, moveSnap.TargetPolygons[0]);
    }

    [Fact]
    public void JointTranslationSession_ReturnsNullWhenMovedPolygonOnlyHasOrphanJoint()
    {
        var document = Document.CreateDefault();
        var moved = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        var unrelated = AddPolygon(
            document,
            new PointD(300, 0),
            new PointD(400, 0),
            new PointD(350, 100));
        moved.Vertices[1].JointId = "orphan";

        var session = JointTranslationSession.Create(document, [moved]);
        Assert.Null(session);

        var moveSnap = MoveSnapSession.Create(document, [moved]);
        Assert.NotNull(moveSnap);
        Assert.Single(moveSnap.TargetPolygons);
        Assert.Same(unrelated, moveSnap.TargetPolygons[0]);
    }

    [Fact]
    public void JointIdMap_ClearsOrphanJointIdsOnSingleClone()
    {
        var document = Document.CreateDefault();
        var single = AddPolygon(
            document,
            new PointD(0, 0),
            new PointD(100, 0),
            new PointD(50, 100));
        single.Vertices[1].JointId = "external-only";

        var map = VertexJointService.CreateJointIdMap([single]);
        Assert.Empty(map);

        VertexJointService.ApplyJointIdMap([single], map);
        Assert.Null(single.Vertices[1].JointId);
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

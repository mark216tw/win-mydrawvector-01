using System.Numerics;
using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Geometry;

public readonly record struct EdgeSnapTarget(
    PolygonObject Polygon,
    int EdgeIndex,
    PointD WorldPoint,
    double Distance);

public static class EdgeSnapService
{
    private const double DuplicateTolerance = 1e-3;

    public static List<PolygonSegment> GetWorldSegments(PolygonObject polygon)
    {
        var localSegments = PolygonGeometry.BuildSegments(polygon);
        var worldSegments = new List<PolygonSegment>(localSegments.Count);
        foreach (var segment in localSegments)
        {
            worldSegments.Add(new PolygonSegment(
                polygon.Transform.LocalToWorld(segment.Start),
                polygon.Transform.LocalToWorld(segment.End),
                segment.IsCurve,
                polygon.Transform.LocalToWorld(segment.Control1),
                polygon.Transform.LocalToWorld(segment.Control2)));
        }

        return worldSegments;
    }

    public static EdgeSnapTarget? FindNearestEdge(
        Document document,
        PointD world,
        double tolerance,
        IReadOnlyCollection<PolygonObject>? excluded = null)
    {
        if (tolerance <= 0)
        {
            return null;
        }

        EdgeSnapTarget? best = null;
        var bestDistance = tolerance;

        foreach (var polygon in document.Objects.OfType<PolygonObject>())
        {
            if (!VertexJointService.IsEditable(document, polygon))
            {
                continue;
            }

            if (excluded is not null && excluded.Contains(polygon))
            {
                continue;
            }

            var bounds = polygon.WorldBounds;
            if (world.X < bounds.X - tolerance ||
                world.X > bounds.Right + tolerance ||
                world.Y < bounds.Y - tolerance ||
                world.Y > bounds.Bottom + tolerance)
            {
                continue;
            }

            var hit = PolygonGeometry.FindClosestEdge(world, GetWorldSegments(polygon));
            if (hit is null)
            {
                continue;
            }

            var distance = double.Hypot(hit.Value.Point.X - world.X, hit.Value.Point.Y - world.Y);
            if (distance > bestDistance)
            {
                continue;
            }

            bestDistance = distance;
            best = new EdgeSnapTarget(polygon, hit.Value.EdgeIndex, hit.Value.Point, distance);
        }

        return best;
    }

    public static int InsertVertexOnEdge(PolygonObject polygon, PointD worldPoint, string? jointId)
    {
        if (polygon.Vertices.Count < 2)
        {
            return -1;
        }

        var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
        for (var i = 0; i < worldVertices.Count; i++)
        {
            if (double.Hypot(worldVertices[i].X - worldPoint.X, worldVertices[i].Y - worldPoint.Y) <= DuplicateTolerance)
            {
                if (jointId is not null)
                {
                    polygon.Vertices[i].JointId = jointId;
                }

                return i;
            }
        }

        var snap = FindNearestEdgeOnPolygon(polygon, worldPoint);
        if (snap is null)
        {
            return -1;
        }

        var insertIndex = snap.Value.EdgeIndex + 1;
        if (insertIndex < 0 || insertIndex > worldVertices.Count)
        {
            return -1;
        }

        var smoothFlags = polygon.Vertices.Select(vertex => vertex.IsSmooth).ToList();
        var jointIds = polygon.Vertices.Select(vertex => vertex.JointId).ToList();
        var startSmooth = smoothFlags[snap.Value.EdgeIndex];
        var endSmooth = smoothFlags[(snap.Value.EdgeIndex + 1) % smoothFlags.Count];

        worldVertices.Insert(insertIndex, snap.Value.WorldPoint);
        smoothFlags.Insert(insertIndex, startSmooth || endSmooth);
        jointIds.Insert(insertIndex, jointId);
        PolygonGeometry.ApplyWorldVertices(polygon, worldVertices, smoothFlags, jointIds);
        return insertIndex;
    }

    public static string? WeldVertexToEdge(
        Document document,
        PolygonObject source,
        int sourceIndex,
        EdgeSnapTarget target)
    {
        if (sourceIndex < 0 || sourceIndex >= source.Vertices.Count)
        {
            return null;
        }

        if (ReferenceEquals(source, target.Polygon) ||
            !VertexJointService.IsEditable(document, target.Polygon))
        {
            return null;
        }

        var existingJointId = source.Vertices[sourceIndex].JointId;
        var jointId = string.IsNullOrEmpty(existingJointId)
            ? Guid.NewGuid().ToString("N")
            : existingJointId!;

        var targetIndex = InsertVertexOnEdge(target.Polygon, target.WorldPoint, jointId);
        if (targetIndex < 0)
        {
            return null;
        }

        source.Vertices[sourceIndex].JointId = jointId;
        var members = VertexJointService.CollectJointMembers(document, source, sourceIndex);
        VertexJointService.MoveMembers(
            VertexJointService.CreateSnapshots(members),
            target.WorldPoint);
        return jointId;
    }

    private static EdgeSnapTarget? FindNearestEdgeOnPolygon(PolygonObject polygon, PointD worldPoint)
    {
        var hit = PolygonGeometry.FindClosestEdge(worldPoint, GetWorldSegments(polygon));
        return hit is null
            ? null
            : new EdgeSnapTarget(polygon, hit.Value.EdgeIndex, hit.Value.Point, hit.Value.Distance);
    }
}

public sealed class MoveSnapSession
{
    private sealed class MovedState
    {
        public required PolygonObject Polygon { get; init; }

        public required List<PointD> StartWorldVertices { get; init; }
    }

    private sealed class StaticTarget
    {
        public required PolygonObject Polygon { get; init; }

        public required List<PolygonSegment> Segments { get; init; }
    }

    private readonly List<MovedState> _moved;
    private readonly List<StaticTarget> _targets;

    private MoveSnapSession(List<MovedState> moved, List<StaticTarget> targets)
    {
        _moved = moved;
        _targets = targets;
    }

    public static MoveSnapSession? Create(
        Document document,
        IReadOnlyList<PolygonObject> movedPolygons,
        IReadOnlyCollection<PolygonObject>? excluded = null)
    {
        if (movedPolygons.Count == 0)
        {
            return null;
        }

        var excludedSet = new HashSet<PolygonObject>(
            excluded ?? Array.Empty<PolygonObject>(),
            ReferenceEqualityComparer.Instance);
        foreach (var polygon in movedPolygons)
        {
            excludedSet.Add(polygon);
        }

        var targets = new List<StaticTarget>();
        foreach (var polygon in document.Objects.OfType<PolygonObject>())
        {
            if (excludedSet.Contains(polygon) || !VertexJointService.IsEditable(document, polygon))
            {
                continue;
            }

            targets.Add(new StaticTarget
            {
                Polygon = polygon,
                Segments = EdgeSnapService.GetWorldSegments(polygon),
            });
        }

        if (targets.Count == 0)
        {
            return null;
        }

        var moved = movedPolygons
            .Select(polygon => new MovedState
            {
                Polygon = polygon,
                StartWorldVertices = PolygonGeometry.GetWorldVertices(polygon),
            })
            .ToList();
        return new MoveSnapSession(moved, targets);
    }

    public IReadOnlyList<PolygonObject> TargetPolygons =>
        _targets.Select(target => target.Polygon).ToList();

    public bool TrySnap(
        double dx,
        double dy,
        double tolerance,
        out PointD snappedPoint,
        out Vector2 offset)
    {
        snappedPoint = default;
        offset = Vector2.Zero;
        if (tolerance <= 0)
        {
            return false;
        }

        var bestDistance = tolerance;
        var found = false;

        foreach (var moved in _moved)
        {
            foreach (var start in moved.StartWorldVertices)
            {
                var current = new PointD(start.X + dx, start.Y + dy);
                foreach (var target in _targets)
                {
                    var bounds = target.Polygon.WorldBounds;
                    if (current.X < bounds.X - tolerance ||
                        current.X > bounds.Right + tolerance ||
                        current.Y < bounds.Y - tolerance ||
                        current.Y > bounds.Bottom + tolerance)
                    {
                        continue;
                    }

                    var hit = PolygonGeometry.FindClosestEdge(current, target.Segments);
                    if (hit is null)
                    {
                        continue;
                    }

                    var distance = double.Hypot(hit.Value.Point.X - current.X, hit.Value.Point.Y - current.Y);
                    if (distance > bestDistance)
                    {
                        continue;
                    }

                    bestDistance = distance;
                    snappedPoint = hit.Value.Point;
                    offset = new Vector2(
                        (float)(hit.Value.Point.X - current.X),
                        (float)(hit.Value.Point.Y - current.Y));
                    found = true;
                }
            }
        }

        return found;
    }
}

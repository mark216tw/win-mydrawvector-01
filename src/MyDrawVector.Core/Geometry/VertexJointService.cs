using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Geometry;

public readonly record struct VertexRef(PolygonObject Polygon, int VertexIndex);

public readonly record struct VertexSnapTarget(
    PolygonObject Polygon,
    int VertexIndex,
    PointD WorldPoint,
    string? JointId);

public sealed class JointEditSnapshot
{
    public required PolygonObject Polygon { get; init; }

    public required List<PointD> WorldPoints { get; init; }

    public required List<bool> SmoothFlags { get; init; }

    public required List<string?> JointIds { get; init; }

    public required List<int> VertexIndices { get; init; }
}

public static class VertexJointService
{
    public static bool IsEditable(Document document, SceneObject sceneObject)
    {
        if (!sceneObject.IsVisible || sceneObject.IsLocked)
        {
            return false;
        }

        var layer = document.FindLayer(sceneObject.LayerId);
        return layer is not null && layer.IsVisible && !layer.IsLocked;
    }

    public static VertexSnapTarget? FindNearestVertex(
        Document document,
        PointD world,
        double tolerance,
        PolygonObject? excludePolygon = null,
        int excludeVertexIndex = -1)
    {
        return FindNearestVertex(
            document,
            world,
            tolerance,
            excludePolygon is null && excludeVertexIndex < 0
                ? null
                : [new VertexRef(excludePolygon!, excludeVertexIndex)]);
    }

    public static VertexSnapTarget? FindNearestVertex(
        Document document,
        PointD world,
        double tolerance,
        IReadOnlyCollection<VertexRef>? excluded)
    {
        if (tolerance <= 0)
        {
            return null;
        }

        VertexSnapTarget? best = null;
        var bestDistance = tolerance;

        foreach (var polygon in document.Objects.OfType<PolygonObject>())
        {
            if (!IsEditable(document, polygon))
            {
                continue;
            }

            var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
            for (var i = 0; i < worldVertices.Count; i++)
            {
                if (excluded is not null && excluded.Contains(new VertexRef(polygon, i)))
                {
                    continue;
                }

                var distance = double.Hypot(world.X - worldVertices[i].X, world.Y - worldVertices[i].Y);
                if (distance > bestDistance)
                {
                    continue;
                }

                bestDistance = distance;
                best = new VertexSnapTarget(
                    polygon,
                    i,
                    worldVertices[i],
                    polygon.Vertices[i].JointId);
            }
        }

        return best;
    }

    public static List<VertexRef> CollectJointMembers(
        Document document,
        PolygonObject owner,
        int vertexIndex)
    {
        var result = new List<VertexRef> { new(owner, vertexIndex) };
        if (vertexIndex < 0 || vertexIndex >= owner.Vertices.Count)
        {
            return result;
        }

        var jointId = owner.Vertices[vertexIndex].JointId;
        if (string.IsNullOrEmpty(jointId))
        {
            return result;
        }

        foreach (var polygon in document.Objects.OfType<PolygonObject>())
        {
            for (var i = 0; i < polygon.Vertices.Count; i++)
            {
                if (ReferenceEquals(polygon, owner) && i == vertexIndex)
                {
                    continue;
                }

                if (string.Equals(polygon.Vertices[i].JointId, jointId, StringComparison.Ordinal))
                {
                    result.Add(new VertexRef(polygon, i));
                }
            }
        }

        return result;
    }

    public static bool HasJointMembers(Document document, PolygonObject owner, int vertexIndex)
    {
        if (vertexIndex < 0 || vertexIndex >= owner.Vertices.Count)
        {
            return false;
        }

        var jointId = owner.Vertices[vertexIndex].JointId;
        if (string.IsNullOrEmpty(jointId))
        {
            return false;
        }

        return CollectJointMembers(document, owner, vertexIndex).Count > 1;
    }

    public static List<JointEditSnapshot> CreateSnapshots(IEnumerable<VertexRef> members)
    {
        var grouped = new Dictionary<PolygonObject, JointEditSnapshot>(ReferenceEqualityComparer.Instance);
        foreach (var member in members)
        {
            if (member.VertexIndex < 0 || member.VertexIndex >= member.Polygon.Vertices.Count)
            {
                continue;
            }

            if (!grouped.TryGetValue(member.Polygon, out var snapshot))
            {
                snapshot = new JointEditSnapshot
                {
                    Polygon = member.Polygon,
                    WorldPoints = PolygonGeometry.GetWorldVertices(member.Polygon),
                    SmoothFlags = member.Polygon.Vertices.Select(v => v.IsSmooth).ToList(),
                    JointIds = member.Polygon.Vertices.Select(v => v.JointId).ToList(),
                    VertexIndices = [],
                };
                grouped[member.Polygon] = snapshot;
            }

            if (!snapshot.VertexIndices.Contains(member.VertexIndex))
            {
                snapshot.VertexIndices.Add(member.VertexIndex);
            }
        }

        return grouped.Values.ToList();
    }

    public static void MoveMembers(IReadOnlyList<JointEditSnapshot> snapshots, PointD targetWorld)
    {
        foreach (var snapshot in snapshots)
        {
            foreach (var index in snapshot.VertexIndices)
            {
                if (index >= 0 && index < snapshot.WorldPoints.Count)
                {
                    snapshot.WorldPoints[index] = targetWorld;
                }
            }

            PolygonGeometry.ApplyWorldVertices(
                snapshot.Polygon,
                snapshot.WorldPoints,
                snapshot.SmoothFlags,
                snapshot.JointIds);
        }
    }

    public static void MoveMember(JointEditSnapshot snapshot, int vertexIndex, PointD targetWorld)
    {
        if (vertexIndex < 0 || vertexIndex >= snapshot.WorldPoints.Count)
        {
            return;
        }

        snapshot.WorldPoints[vertexIndex] = targetWorld;
        PolygonGeometry.ApplyWorldVertices(
            snapshot.Polygon,
            snapshot.WorldPoints,
            snapshot.SmoothFlags,
            snapshot.JointIds);
    }

    public static string Weld(
        Document document,
        VertexRef first,
        VertexRef second,
        PointD targetWorld)
    {
        var members = new HashSet<VertexRef>();
        foreach (var member in CollectJointMembers(document, first.Polygon, first.VertexIndex))
        {
            members.Add(member);
        }

        foreach (var member in CollectJointMembers(document, second.Polygon, second.VertexIndex))
        {
            members.Add(member);
        }

        var jointId = first.Polygon.Vertices[first.VertexIndex].JointId
            ?? second.Polygon.Vertices[second.VertexIndex].JointId
            ?? Guid.NewGuid().ToString("N");

        foreach (var member in members)
        {
            member.Polygon.Vertices[member.VertexIndex].JointId = jointId;
        }

        MoveMembers(CreateSnapshots(members), targetWorld);
        return jointId;
    }

    public static bool Unweld(PolygonObject polygon, int vertexIndex)
    {
        if (vertexIndex < 0 || vertexIndex >= polygon.Vertices.Count)
        {
            return false;
        }

        if (polygon.Vertices[vertexIndex].JointId is null)
        {
            return false;
        }

        polygon.Vertices[vertexIndex].JointId = null;
        return true;
    }

    public static bool BreakJoints(PolygonObject polygon)
    {
        var changed = false;
        foreach (var vertex in polygon.Vertices)
        {
            if (vertex.JointId is not null)
            {
                vertex.JointId = null;
                changed = true;
            }
        }

        return changed;
    }

    public static bool BreakExternalJoints(
        Document document,
        IReadOnlyCollection<PolygonObject> groupPolygons)
    {
        if (groupPolygons.Count == 0)
        {
            return false;
        }

        var groupSet = new HashSet<PolygonObject>(groupPolygons, ReferenceEqualityComparer.Instance);
        var externalJointIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var polygon in document.Objects.OfType<PolygonObject>())
        {
            if (groupSet.Contains(polygon))
            {
                continue;
            }

            foreach (var vertex in polygon.Vertices)
            {
                if (!string.IsNullOrEmpty(vertex.JointId))
                {
                    externalJointIds.Add(vertex.JointId);
                }
            }
        }

        if (externalJointIds.Count == 0)
        {
            return false;
        }

        var internalCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var polygon in groupSet)
        {
            foreach (var vertex in polygon.Vertices)
            {
                if (vertex.JointId is not null && externalJointIds.Contains(vertex.JointId))
                {
                    internalCounts.TryGetValue(vertex.JointId, out var count);
                    internalCounts[vertex.JointId] = count + 1;
                }
            }
        }

        if (internalCounts.Count == 0)
        {
            return false;
        }

        var remap = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (jointId, count) in internalCounts)
        {
            remap[jointId] = count >= 2 ? Guid.NewGuid().ToString("N") : null;
        }

        var changed = false;
        foreach (var polygon in groupSet)
        {
            foreach (var vertex in polygon.Vertices)
            {
                if (vertex.JointId is not null && remap.TryGetValue(vertex.JointId, out var replacement))
                {
                    vertex.JointId = replacement;
                    changed = true;
                }
            }
        }

        return changed;
    }

    public static List<PolygonObject> TranslateJointPartners(
        Document document,
        IReadOnlyList<PolygonObject> movedPolygons)
    {
        var changed = new List<PolygonObject>();
        if (movedPolygons.Count == 0)
        {
            return changed;
        }

        var moved = new HashSet<PolygonObject>(movedPolygons, ReferenceEqualityComparer.Instance);
        var updates = new Dictionary<PolygonObject, Dictionary<int, PointD>>(ReferenceEqualityComparer.Instance);

        foreach (var polygon in movedPolygons)
        {
            var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
            for (var i = 0; i < polygon.Vertices.Count; i++)
            {
                var jointId = polygon.Vertices[i].JointId;
                if (string.IsNullOrEmpty(jointId))
                {
                    continue;
                }

                foreach (var candidate in document.Objects.OfType<PolygonObject>())
                {
                    if (moved.Contains(candidate) || !IsEditable(document, candidate))
                    {
                        continue;
                    }

                    for (var j = 0; j < candidate.Vertices.Count; j++)
                    {
                        if (!string.Equals(candidate.Vertices[j].JointId, jointId, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (!updates.TryGetValue(candidate, out var indices))
                        {
                            indices = [];
                            updates[candidate] = indices;
                        }

                        indices[j] = worldVertices[i];
                    }
                }
            }
        }

        foreach (var (polygon, indices) in updates)
        {
            var worldPoints = PolygonGeometry.GetWorldVertices(polygon);
            var smoothFlags = polygon.Vertices.Select(v => v.IsSmooth).ToList();
            var jointIds = polygon.Vertices.Select(v => v.JointId).ToList();
            foreach (var (index, point) in indices)
            {
                if (index >= 0 && index < worldPoints.Count)
                {
                    worldPoints[index] = point;
                }
            }

            PolygonGeometry.ApplyWorldVertices(polygon, worldPoints, smoothFlags, jointIds);
            changed.Add(polygon);
        }

        return changed;
    }

    public static Dictionary<string, string> CreateJointIdMap(IEnumerable<PolygonObject> polygons)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var polygon in polygons)
        {
            foreach (var vertex in polygon.Vertices)
            {
                if (string.IsNullOrEmpty(vertex.JointId))
                {
                    continue;
                }

                counts.TryGetValue(vertex.JointId, out var count);
                counts[vertex.JointId] = count + 1;
            }
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (jointId, count) in counts)
        {
            if (count >= 2)
            {
                map[jointId] = Guid.NewGuid().ToString("N");
            }
        }

        return map;
    }

    public static void ApplyJointIdMap(IEnumerable<PolygonObject> polygons, IReadOnlyDictionary<string, string> map)
    {
        foreach (var polygon in polygons)
        {
            foreach (var vertex in polygon.Vertices)
            {
                if (vertex.JointId is null)
                {
                    continue;
                }

                vertex.JointId = map.TryGetValue(vertex.JointId, out var remapped)
                    ? remapped
                    : null;
            }
        }
    }
}

public sealed class JointTranslationSession
{
    private sealed class PartnerState
    {
        public required PolygonObject Polygon { get; init; }

        public required List<PointD> WorldPoints { get; init; }

        public required List<bool> SmoothFlags { get; init; }

        public required List<string?> JointIds { get; init; }

        public Dictionary<int, PointD> Targets { get; } = [];
    }

    private readonly List<PartnerState> _partners;

    private JointTranslationSession(List<PartnerState> partners)
    {
        _partners = partners;
    }

    public IReadOnlyList<PolygonObject> AffectedPolygons =>
        _partners.Select(partner => partner.Polygon).ToList();

    public static JointTranslationSession? Create(
        Document document,
        IReadOnlyList<PolygonObject> movedPolygons)
    {
        if (movedPolygons.Count == 0)
        {
            return null;
        }

        var moved = new HashSet<PolygonObject>(movedPolygons, ReferenceEqualityComparer.Instance);
        var partners = new Dictionary<PolygonObject, PartnerState>(ReferenceEqualityComparer.Instance);

        foreach (var polygon in movedPolygons)
        {
            var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
            for (var i = 0; i < polygon.Vertices.Count; i++)
            {
                var jointId = polygon.Vertices[i].JointId;
                if (string.IsNullOrEmpty(jointId))
                {
                    continue;
                }

                foreach (var candidate in document.Objects.OfType<PolygonObject>())
                {
                    if (moved.Contains(candidate) || !VertexJointService.IsEditable(document, candidate))
                    {
                        continue;
                    }

                    for (var j = 0; j < candidate.Vertices.Count; j++)
                    {
                        if (!string.Equals(candidate.Vertices[j].JointId, jointId, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (!partners.TryGetValue(candidate, out var state))
                        {
                            state = new PartnerState
                            {
                                Polygon = candidate,
                                WorldPoints = PolygonGeometry.GetWorldVertices(candidate),
                                SmoothFlags = candidate.Vertices.Select(v => v.IsSmooth).ToList(),
                                JointIds = candidate.Vertices.Select(v => v.JointId).ToList(),
                            };
                            partners[candidate] = state;
                        }

                        state.Targets[j] = worldVertices[i];
                    }
                }
            }
        }

        return partners.Count == 0
            ? null
            : new JointTranslationSession(partners.Values.ToList());
    }

    public IReadOnlyList<PolygonObject> Apply(double dx, double dy)
    {
        var changed = new List<PolygonObject>(_partners.Count);
        foreach (var partner in _partners)
        {
            foreach (var (index, startPoint) in partner.Targets)
            {
                if (index >= 0 && index < partner.WorldPoints.Count)
                {
                    partner.WorldPoints[index] = new PointD(startPoint.X + dx, startPoint.Y + dy);
                }
            }

            PolygonGeometry.ApplyWorldVertices(
                partner.Polygon,
                partner.WorldPoints,
                partner.SmoothFlags,
                partner.JointIds);
            changed.Add(partner.Polygon);
        }

        return changed;
    }
}


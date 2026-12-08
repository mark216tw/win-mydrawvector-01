using MyDrawVector.Core.Export;
using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Geometry;

public sealed class GroupScaleSession
{
    private const double MinPolygonSpan = 1.0;

    private sealed class MemberState
    {
        public required SceneObject Item { get; init; }

        public required ObjectTransform StartTransform { get; init; }

        public List<PointD>? StartWorldVertices { get; init; }

        public List<bool>? SmoothFlags { get; init; }

        public double WorldSpanX { get; init; }

        public double WorldSpanY { get; init; }
    }

    private readonly List<MemberState> _members;

    private GroupScaleSession(List<MemberState> members)
    {
        _members = members;
    }

    public static GroupScaleSession Create(IReadOnlyList<SceneObject> selection)
    {
        var members = new List<MemberState>(selection.Count);
        foreach (var item in selection)
        {
            if (item is PolygonObject polygon && polygon.Vertices.Count > 0)
            {
                var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
                var minX = worldVertices.Min(p => p.X);
                var maxX = worldVertices.Max(p => p.X);
                var minY = worldVertices.Min(p => p.Y);
                var maxY = worldVertices.Max(p => p.Y);

                members.Add(new MemberState
                {
                    Item = item,
                    StartTransform = item.Transform.Clone(),
                    StartWorldVertices = worldVertices,
                    SmoothFlags = polygon.Vertices.Select(v => v.IsSmooth).ToList(),
                    WorldSpanX = maxX - minX,
                    WorldSpanY = maxY - minY,
                });
            }
            else
            {
                members.Add(new MemberState
                {
                    Item = item,
                    StartTransform = item.Transform.Clone(),
                });
            }
        }

        return new GroupScaleSession(members);
    }

    public (double ScaleX, double ScaleY) ClampScale(
        double scaleX,
        double scaleY,
        double minObjectSize,
        bool lockAspect)
    {
        var minScaleX = 1e-4;
        var minScaleY = 1e-4;

        foreach (var member in _members)
        {
            if (member.StartWorldVertices is not null)
            {
                if (member.WorldSpanX > 1e-6)
                {
                    minScaleX = Math.Max(minScaleX, MinPolygonSpan / member.WorldSpanX);
                }

                if (member.WorldSpanY > 1e-6)
                {
                    minScaleY = Math.Max(minScaleY, MinPolygonSpan / member.WorldSpanY);
                }
            }
            else
            {
                if (member.StartTransform.Width > 1e-6)
                {
                    minScaleX = Math.Max(minScaleX, minObjectSize / member.StartTransform.Width);
                }

                if (member.StartTransform.Height > 1e-6)
                {
                    minScaleY = Math.Max(minScaleY, minObjectSize / member.StartTransform.Height);
                }
            }
        }

        if (lockAspect)
        {
            var minUniform = Math.Max(minScaleX, minScaleY);
            var uniform = Math.Max(minUniform, Math.Max(scaleX, scaleY));
            return (uniform, uniform);
        }

        return (Math.Max(minScaleX, scaleX), Math.Max(minScaleY, scaleY));
    }

    public void Apply(PointD anchor, double scaleX, double scaleY, double minObjectSize, bool lockAspect = false)
    {
        var (clampedX, clampedY) = ClampScale(scaleX, scaleY, minObjectSize, lockAspect);

        foreach (var member in _members)
        {
            if (member.Item is PolygonObject polygon &&
                member.StartWorldVertices is not null &&
                member.SmoothFlags is not null)
            {
                var scaledVertices = new PointD[member.StartWorldVertices.Count];
                for (var i = 0; i < member.StartWorldVertices.Count; i++)
                {
                    var p = member.StartWorldVertices[i];
                    scaledVertices[i] = new PointD(
                        anchor.X + ((p.X - anchor.X) * clampedX),
                        anchor.Y + ((p.Y - anchor.Y) * clampedY));
                }

                polygon.Transform.Rotation = member.StartTransform.Rotation;
                polygon.Transform.FlipH = member.StartTransform.FlipH;
                polygon.Transform.FlipV = member.StartTransform.FlipV;
                PolygonGeometry.ApplyWorldVertices(
                    polygon,
                    scaledVertices,
                    member.SmoothFlags);
                continue;
            }

            var target = member.StartTransform.Clone();
            target.ScaleAround(anchor, clampedX, clampedY);
            member.Item.Transform.CenterX = target.CenterX;
            member.Item.Transform.CenterY = target.CenterY;
            member.Item.Transform.Width = target.Width;
            member.Item.Transform.Height = target.Height;
            if (member.Item is TextObject textItem)
            {
                var changesX = Math.Abs(clampedX - 1.0) > 1e-6;
                var changesY = Math.Abs(clampedY - 1.0) > 1e-6;
                if (changesX || changesY)
                {
                    textItem.FontSize = ExportTextLayout.FitFontSize(textItem);
                }
            }
        }
    }
}

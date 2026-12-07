using System.Numerics;
using System.Text.Json.Serialization;
using MyDrawVector.Core.Geometry;

namespace MyDrawVector.Core.Models;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ShapeObject), "shape")]
[JsonDerivedType(typeof(TextObject), "text")]
[JsonDerivedType(typeof(ImageObject), "image")]
[JsonDerivedType(typeof(PathObject), "path")]
[JsonDerivedType(typeof(PolygonObject), "polygon")]
public abstract class SceneObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    public string LayerId { get; set; } = string.Empty;

    public int ZIndex { get; set; }

    public ObjectTransform Transform { get; set; } = new();

    public double Opacity { get; set; } = 1;

    public bool IsVisible { get; set; } = true;

    public bool IsLocked { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? GroupIds { get; set; }

    [JsonIgnore]
    public string? OutermostGroupId => GroupIds is { Count: > 0 } ? GroupIds[^1] : null;

    [JsonIgnore]
    public virtual RectD WorldBounds => Transform.GetBounds();

    protected RectD BoundsFromLocalPoints(IReadOnlyList<PointD> localPoints)
    {
        if (localPoints.Count == 0)
        {
            return Transform.GetBounds();
        }

        var matrix = Transform.ToMatrix();
        var first = Vector2.Transform(new Vector2((float)localPoints[0].X, (float)localPoints[0].Y), matrix);
        double minX = first.X;
        double maxX = first.X;
        double minY = first.Y;
        double maxY = first.Y;

        for (var i = 1; i < localPoints.Count; i++)
        {
            var pt = Vector2.Transform(new Vector2((float)localPoints[i].X, (float)localPoints[i].Y), matrix);
            if (pt.X < minX)
            {
                minX = pt.X;
            }

            if (pt.X > maxX)
            {
                maxX = pt.X;
            }

            if (pt.Y < minY)
            {
                minY = pt.Y;
            }

            if (pt.Y > maxY)
            {
                maxY = pt.Y;
            }
        }

        return new RectD(minX, minY, maxX - minX, maxY - minY);
    }

    public PointD ToLocal(PointD world)
    {
        return Transform.WorldToLocal(world);
    }

    public bool HitTest(PointD world)
    {
        if (!IsVisible || IsLocked)
        {
            return false;
        }

        var local = ToLocal(world);
        return ContainsLocal(local);
    }

    public virtual bool ContainsLocal(PointD local)
    {
        return local.X >= 0 && local.X <= Transform.Width && local.Y >= 0 && local.Y <= Transform.Height;
    }

    public abstract SceneObject Clone();

    protected void CopyBaseTo(SceneObject target)
    {
        target.Id = Id;
        target.Name = Name;
        target.LayerId = LayerId;
        target.ZIndex = ZIndex;
        target.Transform = Transform.Clone();
        target.Opacity = Opacity;
        target.IsVisible = IsVisible;
        target.IsLocked = IsLocked;
        target.GroupIds = GroupIds is { Count: > 0 } ? [.. GroupIds] : null;
    }
}

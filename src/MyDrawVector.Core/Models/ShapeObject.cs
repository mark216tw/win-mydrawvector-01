using MyDrawVector.Core.Export;
using MyDrawVector.Core.Geometry;

namespace MyDrawVector.Core.Models;

public sealed class ShapeObject : SceneObject
{
    public ShapeKind Kind { get; set; } = ShapeKind.Rectangle;

    public string Fill { get; set; } = "#FF4F9CFF";

    public string Stroke { get; set; } = "#FF1F2937";

    public double StrokeWidth { get; set; } = 2;

    public string Dash { get; set; } = "solid";

    public double CornerRadius { get; set; } = 12;

    public bool IsFilled { get; set; } = true;

    public bool IsStroked { get; set; } = true;

    public override RectD WorldBounds
    {
        get
        {
            switch (Kind)
            {
                case ShapeKind.Rectangle:
                case ShapeKind.RoundedRectangle:
                    return Transform.GetBounds();
                case ShapeKind.Ellipse:
                    {
                        var a = Transform.Width / 2;
                        var b = Transform.Height / 2;
                        var rad = Transform.Rotation * Math.PI / 180.0;
                        var cos = Math.Cos(rad);
                        var sin = Math.Sin(rad);
                        var halfW = Math.Sqrt((a * cos * a * cos) + (b * sin * b * sin));
                        var halfH = Math.Sqrt((a * sin * a * sin) + (b * cos * b * cos));
                        return new RectD(Transform.CenterX - halfW, Transform.CenterY - halfH, halfW * 2, halfH * 2);
                    }
                case ShapeKind.Line:
                case ShapeKind.Arrow:
                    return BoundsFromLocalPoints(ExportGeometry.BuildLinePoints(this));
                default:
                    return BoundsFromLocalPoints(ExportGeometry.BuildShapePoints(this));
            }
        }
    }

    public override bool ContainsLocal(PointD local)
    {
        var width = Transform.Width;
        var height = Transform.Height;
        if (Kind is ShapeKind.Line or ShapeKind.Arrow)
        {
            if (width <= 0 && height <= 0)
            {
                return false;
            }

            var minHitBand = Math.Max(16.0, StrokeWidth + 8.0);
            var padX = Math.Max(0, (minHitBand - width) / 2.0);
            var padY = Math.Max(0, (minHitBand - height) / 2.0);
            return local.X >= -padX && local.X <= width + padX &&
                   local.Y >= -padY && local.Y <= height + padY;
        }

        if (width <= 0 || height <= 0)
        {
            return false;
        }

        if (Kind == ShapeKind.Ellipse)
        {
            var nx = ((local.X - (width / 2)) / (width / 2));
            var ny = ((local.Y - (height / 2)) / (height / 2));
            return (nx * nx) + (ny * ny) <= 1.0;
        }

        return base.ContainsLocal(local);
    }

    public override SceneObject Clone()
    {
        var clone = new ShapeObject();
        CopyBaseTo(clone);
        clone.Kind = Kind;
        clone.Fill = Fill;
        clone.Stroke = Stroke;
        clone.StrokeWidth = StrokeWidth;
        clone.Dash = Dash;
        clone.CornerRadius = CornerRadius;
        clone.IsFilled = IsFilled;
        clone.IsStroked = IsStroked;
        return clone;
    }
}

using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Export;

public static class ExportGeometry
{
    public static List<PointD> BuildShapePoints(ShapeObject shape)
    {
        var width = Math.Max(1, shape.Transform.Width);
        var height = Math.Max(1, shape.Transform.Height);
        var points = new List<PointD>();

        switch (shape.Kind)
        {
            case ShapeKind.Triangle:
                points.Add(new PointD(width / 2, 0));
                points.Add(new PointD(width, height));
                points.Add(new PointD(0, height));
                break;
            case ShapeKind.Diamond:
                points.Add(new PointD(width / 2, 0));
                points.Add(new PointD(width, height / 2));
                points.Add(new PointD(width / 2, height));
                points.Add(new PointD(0, height / 2));
                break;
            case ShapeKind.Pentagon:
                AddRegularPolygon(points, width, height, 5);
                break;
            case ShapeKind.Hexagon:
                AddRegularPolygon(points, width, height, 6);
                break;
            case ShapeKind.Star:
                AddStar(points, width, height, 5);
                break;
            case ShapeKind.SpeechBubble:
                points.Add(new PointD(0, 0));
                points.Add(new PointD(width, 0));
                points.Add(new PointD(width, height * 0.78));
                points.Add(new PointD(width * 0.42, height * 0.78));
                points.Add(new PointD(width * 0.28, height));
                points.Add(new PointD(width * 0.28, height * 0.78));
                points.Add(new PointD(0, height * 0.78));
                break;
            default:
                points.Add(new PointD(0, 0));
                points.Add(new PointD(width, 0));
                points.Add(new PointD(width, height));
                points.Add(new PointD(0, height));
                break;
        }

        return points;
    }

    public static List<PointD> BuildLinePoints(ShapeObject shape)
    {
        var width = Math.Max(0, shape.Transform.Width);
        var height = Math.Max(0, shape.Transform.Height);
        if (width < 1e-3 && height < 1e-3)
        {
            width = 1;
        }
        var points = new List<PointD>
        {
            new(0, 0),
            new(width, height),
        };

        if (shape.Kind != ShapeKind.Arrow)
        {
            return points;
        }

        var dx = width;
        var dy = height;
        var length = Math.Sqrt((dx * dx) + (dy * dy));
        if (length <= 0.001)
        {
            return points;
        }

        var ux = dx / length;
        var uy = dy / length;
        var head = Math.Min(16, length * 0.35);
        var px = -uy;
        var py = ux;
        var tip = new PointD(width, height);
        points.Add(new PointD(
            tip.X - (ux * head) + (px * head * 0.55),
            tip.Y - (uy * head) + (py * head * 0.55)));
        points.Add(tip);
        points.Add(new PointD(
            tip.X - (ux * head) - (px * head * 0.55),
            tip.Y - (uy * head) - (py * head * 0.55)));
        return points;
    }

    public static List<PointD> BuildFreehandPoints(PathObject path)
    {
        var width = Math.Max(1, path.Transform.Width);
        var height = Math.Max(1, path.Transform.Height);
        return path.Points
            .Select(point => new PointD(point.X * width, point.Y * height))
            .ToList();
    }

    public static double RoundedRadius(ShapeObject shape)
    {
        if (shape.Kind != ShapeKind.RoundedRectangle)
        {
            return 0;
        }

        var max = Math.Min(Math.Max(1, shape.Transform.Width), Math.Max(1, shape.Transform.Height)) / 2;
        return Math.Clamp(shape.CornerRadius, 0, max);
    }

    private static void AddRegularPolygon(List<PointD> points, double width, double height, int count)
    {
        var raw = new List<PointD>(count);
        for (var i = 0; i < count; i++)
        {
            var angle = (-Math.PI / 2) + (i * 2 * Math.PI / count);
            raw.Add(new PointD(Math.Cos(angle), Math.Sin(angle)));
        }

        AddNormalizedPoints(points, raw, width, height);
    }

    private static void AddStar(List<PointD> points, double width, double height, int pointsCount)
    {
        var raw = new List<PointD>(pointsCount * 2);
        for (var i = 0; i < pointsCount * 2; i++)
        {
            var angle = (-Math.PI / 2) + (i * Math.PI / pointsCount);
            var factor = i % 2 == 0 ? 1.0 : 0.42;
            raw.Add(new PointD(factor * Math.Cos(angle), factor * Math.Sin(angle)));
        }

        AddNormalizedPoints(points, raw, width, height);
    }

    private static void AddNormalizedPoints(List<PointD> target, List<PointD> raw, double width, double height)
    {
        if (raw.Count == 0)
        {
            return;
        }

        var minX = raw[0].X;
        var maxX = raw[0].X;
        var minY = raw[0].Y;
        var maxY = raw[0].Y;
        for (var i = 1; i < raw.Count; i++)
        {
            minX = Math.Min(minX, raw[i].X);
            maxX = Math.Max(maxX, raw[i].X);
            minY = Math.Min(minY, raw[i].Y);
            maxY = Math.Max(maxY, raw[i].Y);
        }

        var spanX = Math.Max(1e-6, maxX - minX);
        var spanY = Math.Max(1e-6, maxY - minY);
        foreach (var point in raw)
        {
            target.Add(new PointD(
                (point.X - minX) / spanX * width,
                (point.Y - minY) / spanY * height));
        }
    }
}

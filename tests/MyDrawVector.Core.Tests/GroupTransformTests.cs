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
}

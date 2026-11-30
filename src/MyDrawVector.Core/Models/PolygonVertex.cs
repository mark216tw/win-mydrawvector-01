namespace MyDrawVector.Core.Models;

public sealed class PolygonVertex
{
    public PolygonVertex()
    {
    }

    public PolygonVertex(double x, double y, bool isSmooth = false, string? jointId = null)
    {
        X = x;
        Y = y;
        IsSmooth = isSmooth;
        JointId = jointId;
    }

    public double X { get; set; }

    public double Y { get; set; }

    public bool IsSmooth { get; set; }

    public string? JointId { get; set; }

    public PolygonVertex Clone()
    {
        return new PolygonVertex(X, Y, IsSmooth, JointId);
    }
}

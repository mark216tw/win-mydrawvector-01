namespace MyDrawVector.Core.Models;

public sealed class GroupInfo
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public double Rotation { get; set; }

    public GroupInfo Clone()
    {
        return new GroupInfo
        {
            Id = Id,
            Name = Name,
            Rotation = Rotation,
        };
    }
}

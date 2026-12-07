namespace MyDrawVector.ViewModels;

public sealed record ObjectListItem(
    string Key,
    string Name,
    bool IsVisible,
    bool IsLocked,
    bool IsGroup,
    string? GroupId,
    string? ObjectId,
    int MemberCount)
{
    public string DisplayName => IsGroup ? $"{Name}（{MemberCount}）" : Name;
}

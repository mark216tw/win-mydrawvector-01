namespace MyDrawVector.ViewModels;

public sealed record LayerListItem(
    string Id,
    string Name,
    bool IsVisible,
    bool IsLocked,
    int Order);

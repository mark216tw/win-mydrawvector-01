using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Editing;

public static class GroupService
{
    public static bool CanGroup(IReadOnlyList<SceneObject> selection)
    {
        if (selection.Count < 2)
        {
            return false;
        }

        var distinctUnits = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selection)
        {
            distinctUnits.Add(item.OutermostGroupId ?? item.Id);
            if (distinctUnits.Count >= 2)
            {
                return true;
            }
        }

        return false;
    }

    public static bool CanUngroup(IReadOnlyList<SceneObject> selection)
    {
        return selection.Any(item => item.OutermostGroupId is not null);
    }

    public static bool IsSingleGroup(IReadOnlyList<SceneObject> selection)
    {
        if (selection.Count < 2)
        {
            return false;
        }

        var firstGroupId = selection[0].OutermostGroupId;
        if (string.IsNullOrWhiteSpace(firstGroupId))
        {
            return false;
        }

        for (var i = 1; i < selection.Count; i++)
        {
            if (!string.Equals(selection[i].OutermostGroupId, firstGroupId, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static string? GetSingleGroupId(IReadOnlyList<SceneObject> selection)
    {
        return IsSingleGroup(selection) ? selection[0].OutermostGroupId : null;
    }

    public static string? Group(IReadOnlyList<SceneObject> selection)
    {
        if (!CanGroup(selection))
        {
            return null;
        }

        var groupId = Guid.NewGuid().ToString("N");
        var seen = new HashSet<SceneObject>(ReferenceEqualityComparer.Instance);
        foreach (var item in selection)
        {
            if (!seen.Add(item))
            {
                continue;
            }

            item.GroupIds ??= [];
            item.GroupIds.Add(groupId);
        }

        return groupId;
    }

    public static (string GroupId, List<SceneObject> Members)? Group(
        Document document,
        IReadOnlyList<SceneObject> selection,
        string? preferredLayerId = null,
        string? groupName = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        var members = ExpandToCompleteGroups(document, selection);
        if (!CanGroup(members))
        {
            return null;
        }

        var targetLayerId = ResolveTargetLayerId(document, members, preferredLayerId);
        var memberSet = new HashSet<SceneObject>(members, ReferenceEqualityComparer.Instance);

        var orderedMembers = document.OrderedObjects()
            .Where(memberSet.Contains)
            .ToList();
        foreach (var item in members)
        {
            if (!orderedMembers.Contains(item))
            {
                orderedMembers.Add(item);
            }
        }

        var groupId = Guid.NewGuid().ToString("N");
        foreach (var item in orderedMembers)
        {
            item.GroupIds ??= [];
            item.GroupIds.Add(groupId);
            item.LayerId = targetLayerId;
        }

        CompactGroupZOrder(document, targetLayerId, orderedMembers, memberSet);
        document.NormalizeZIndexes();
        document.GetOrCreateGroup(groupId, groupName);

        return (groupId, orderedMembers);
    }

    public static bool Ungroup(IReadOnlyList<SceneObject> selection)
    {
        if (!CanUngroup(selection))
        {
            return false;
        }

        var changed = false;
        var seen = new HashSet<SceneObject>(ReferenceEqualityComparer.Instance);
        foreach (var item in selection)
        {
            if (!seen.Add(item))
            {
                continue;
            }

            if (item.GroupIds is { Count: > 0 })
            {
                item.GroupIds.RemoveAt(item.GroupIds.Count - 1);
                if (item.GroupIds.Count == 0)
                {
                    item.GroupIds = null;
                }

                changed = true;
            }
        }

        return changed;
    }

    public static bool Ungroup(Document document, IReadOnlyList<SceneObject> selection)
    {
        ArgumentNullException.ThrowIfNull(document);

        var targets = ExpandToCompleteGroups(document, selection);
        if (!Ungroup(targets))
        {
            return false;
        }

        NormalizeGroups(document);
        return true;
    }

    public static List<SceneObject> GetAllGroupMembers(Document document, string groupId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return [];
        }

        return document.OrderedObjects()
            .Where(item => string.Equals(item.OutermostGroupId, groupId, StringComparison.Ordinal))
            .ToList();
    }

    public static List<SceneObject> GetSelectableGroupMembers(Document document, SceneObject target)
    {
        var groupId = target.OutermostGroupId;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return [target];
        }

        var members = document.OrderedObjects()
            .Where(item => string.Equals(item.OutermostGroupId, groupId, StringComparison.Ordinal))
            .Where(item => IsSelectable(document, item))
            .ToList();

        if (!members.Contains(target))
        {
            members.Add(target);
        }

        return members;
    }

    public static List<SceneObject> ExpandSelectionToGroups(Document document, IEnumerable<SceneObject> items)
    {
        var result = new List<SceneObject>();
        var seen = new HashSet<SceneObject>(ReferenceEqualityComparer.Instance);

        foreach (var item in items)
        {
            foreach (var member in GetSelectableGroupMembers(document, item))
            {
                if (seen.Add(member))
                {
                    result.Add(member);
                }
            }
        }

        return result;
    }

    public static List<SceneObject> ExpandToCompleteGroups(Document document, IEnumerable<SceneObject> items)
    {
        var result = new List<SceneObject>();
        var seen = new HashSet<SceneObject>(ReferenceEqualityComparer.Instance);

        foreach (var item in items)
        {
            var groupId = item.OutermostGroupId;
            if (string.IsNullOrWhiteSpace(groupId))
            {
                if (seen.Add(item))
                {
                    result.Add(item);
                }

                continue;
            }

            var members = GetAllGroupMembers(document, groupId);
            if (members.Count == 0)
            {
                if (seen.Add(item))
                {
                    result.Add(item);
                }

                continue;
            }

            foreach (var member in members)
            {
                if (seen.Add(member))
                {
                    result.Add(member);
                }
            }
        }

        return result;
    }

    public static void NormalizeGroups(Document document)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in document.Objects)
        {
            if (item.GroupIds is null || item.GroupIds.Count == 0)
            {
                item.GroupIds = null;
                continue;
            }

            foreach (var groupId in item.GroupIds)
            {
                if (string.IsNullOrWhiteSpace(groupId))
                {
                    continue;
                }

                counts.TryGetValue(groupId, out var count);
                counts[groupId] = count + 1;
            }
        }

        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in counts)
        {
            if (pair.Value >= 2)
            {
                activeIds.Add(pair.Key);
            }
        }

        foreach (var item in document.Objects)
        {
            if (item.GroupIds is null)
            {
                continue;
            }

            item.GroupIds.RemoveAll(id => string.IsNullOrWhiteSpace(id) || !activeIds.Contains(id));
            if (item.GroupIds.Count == 0)
            {
                item.GroupIds = null;
            }
        }

        if (document.Groups is not null)
        {
            document.Groups.RemoveAll(g => string.IsNullOrWhiteSpace(g.Id) || !activeIds.Contains(g.Id));
            if (document.Groups.Count == 0)
            {
                document.Groups = null;
            }
        }
    }

    public static void RemapGroupIds(IReadOnlyList<SceneObject> clones)
    {
        RemapGroupIds(document: null, clones);
    }

    public static void RemapGroupIds(Document? document, IReadOnlyList<SceneObject> clones)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in clones)
        {
            if (item.GroupIds is null || item.GroupIds.Count == 0)
            {
                item.GroupIds = null;
                continue;
            }

            foreach (var groupId in item.GroupIds)
            {
                if (string.IsNullOrWhiteSpace(groupId))
                {
                    continue;
                }

                counts.TryGetValue(groupId, out var count);
                counts[groupId] = count + 1;
            }
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in counts)
        {
            if (pair.Value >= 2)
            {
                var newId = Guid.NewGuid().ToString("N");
                map[pair.Key] = newId;
                if (document is not null)
                {
                    var sourceInfo = document.FindGroup(pair.Key);
                    var created = document.GetOrCreateGroup(newId);
                    if (sourceInfo is not null)
                    {
                        created.Rotation = sourceInfo.Rotation;
                    }
                }
            }
        }

        foreach (var item in clones)
        {
            if (item.GroupIds is null)
            {
                continue;
            }

            var remapped = new List<string>(item.GroupIds.Count);
            foreach (var groupId in item.GroupIds)
            {
                if (map.TryGetValue(groupId, out var newId))
                {
                    remapped.Add(newId);
                }
            }

            item.GroupIds = remapped.Count > 0 ? remapped : null;
        }
    }

    public static string GetGroupDisplayName(Document document, string groupId)
    {
        var info = document.FindGroup(groupId);
        return info is not null && !string.IsNullOrWhiteSpace(info.Name)
            ? info.Name
            : "群組";
    }

    private static string ResolveTargetLayerId(
        Document document,
        IReadOnlyList<SceneObject> members,
        string? preferredLayerId)
    {
        if (!string.IsNullOrWhiteSpace(preferredLayerId) &&
            document.FindLayer(preferredLayerId) is not null &&
            members.Any(m => string.Equals(m.LayerId, preferredLayerId, StringComparison.Ordinal)))
        {
            return preferredLayerId;
        }

        var layerOrders = document.Layers.ToDictionary(l => l.Id, l => l.Order, StringComparer.Ordinal);
        var bestLayerId = members
            .Where(m => layerOrders.ContainsKey(m.LayerId))
            .OrderByDescending(m => layerOrders[m.LayerId])
            .ThenByDescending(m => m.ZIndex)
            .Select(m => m.LayerId)
            .FirstOrDefault();

        return bestLayerId ?? document.Layers.OrderBy(l => l.Order).First().Id;
    }

    private static void CompactGroupZOrder(
        Document document,
        string layerId,
        List<SceneObject> orderedMembers,
        HashSet<SceneObject> memberSet)
    {
        var layerObjects = document.ObjectsInLayer(layerId).ToList();
        var insertIndex = -1;
        for (var i = 0; i < layerObjects.Count; i++)
        {
            if (memberSet.Contains(layerObjects[i]))
            {
                insertIndex = i;
            }
        }

        var nonMembersBefore = new List<SceneObject>();
        var nonMembersAfter = new List<SceneObject>();
        for (var i = 0; i < layerObjects.Count; i++)
        {
            if (memberSet.Contains(layerObjects[i]))
            {
                continue;
            }

            if (insertIndex < 0 || i < insertIndex)
            {
                nonMembersBefore.Add(layerObjects[i]);
            }
            else
            {
                nonMembersAfter.Add(layerObjects[i]);
            }
        }

        var reordered = new List<SceneObject>(nonMembersBefore.Count + orderedMembers.Count + nonMembersAfter.Count);
        reordered.AddRange(nonMembersBefore);
        reordered.AddRange(orderedMembers);
        reordered.AddRange(nonMembersAfter);

        for (var i = 0; i < reordered.Count; i++)
        {
            reordered[i].ZIndex = i;
        }
    }

    private static bool IsSelectable(Document document, SceneObject item)
    {
        if (!item.IsVisible || item.IsLocked)
        {
            return false;
        }

        var layer = document.FindLayer(item.LayerId);
        return layer is not null && layer.IsVisible && !layer.IsLocked;
    }
}

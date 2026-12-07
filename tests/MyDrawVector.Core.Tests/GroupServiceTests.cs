using MyDrawVector.Core.Editing;
using MyDrawVector.Core.Models;
using MyDrawVector.Core.Serialization;
using Xunit;

namespace MyDrawVector.Core.Tests;

public sealed class GroupServiceTests
{
    [Fact]
    public void GroupAndUngroup_SupportsNestedGroups()
    {
        var a = new ShapeObject { Name = "A" };
        var b = new ShapeObject { Name = "B" };
        var c = new ShapeObject { Name = "C" };

        Assert.False(GroupService.CanGroup([a]));
        Assert.True(GroupService.CanGroup([a, b]));
        Assert.False(GroupService.CanUngroup([a, b]));

        var g1 = GroupService.Group([a, b]);
        Assert.NotNull(g1);
        Assert.Equal(g1, a.OutermostGroupId);
        Assert.Equal(g1, b.OutermostGroupId);
        Assert.True(GroupService.IsSingleGroup([a, b]));
        Assert.False(GroupService.CanGroup([a, b]));
        Assert.True(GroupService.CanUngroup([a, b]));

        // Group {A, B} with C -> nested group g2
        Assert.True(GroupService.CanGroup([a, b, c]));
        var g2 = GroupService.Group([a, b, c]);
        Assert.NotNull(g2);
        Assert.NotEqual(g1, g2);
        Assert.Equal(g2, a.OutermostGroupId);
        Assert.Equal(g2, b.OutermostGroupId);
        Assert.Equal(g2, c.OutermostGroupId);

        // First ungroup removes g2, preserving g1 on A and B
        Assert.True(GroupService.Ungroup([a, b, c]));
        Assert.Equal(g1, a.OutermostGroupId);
        Assert.Equal(g1, b.OutermostGroupId);
        Assert.Null(c.OutermostGroupId);
        Assert.Null(c.GroupIds);

        // Second ungroup removes g1
        Assert.True(GroupService.Ungroup([a, b]));
        Assert.Null(a.OutermostGroupId);
        Assert.Null(b.OutermostGroupId);
        Assert.Null(a.GroupIds);
        Assert.Null(b.GroupIds);
    }

    [Fact]
    public void ExpandSelectionToGroups_IncludesAllSelectableMembers()
    {
        var doc = Document.CreateDefault();
        var layerId = doc.Layers[0].Id;

        var a = new ShapeObject { LayerId = layerId, ZIndex = 0 };
        var b = new ShapeObject { LayerId = layerId, ZIndex = 1 };
        var c = new ShapeObject { LayerId = layerId, ZIndex = 2, IsLocked = true };
        var d = new ShapeObject { LayerId = layerId, ZIndex = 3 };
        doc.Objects.AddRange([a, b, c, d]);

        GroupService.Group([a, b, c]);

        var members = GroupService.GetSelectableGroupMembers(doc, a);
        Assert.Equal(2, members.Count);
        Assert.Contains(a, members);
        Assert.Contains(b, members);
        Assert.DoesNotContain(c, members);

        var expanded = GroupService.ExpandSelectionToGroups(doc, [a, d]);
        Assert.Equal(3, expanded.Count);
        Assert.Contains(a, expanded);
        Assert.Contains(b, expanded);
        Assert.Contains(d, expanded);
    }

    [Fact]
    public void NormalizeGroups_RemovesSingletonGroupIds()
    {
        var doc = Document.CreateDefault();
        var layerId = doc.Layers[0].Id;

        var a = new ShapeObject { LayerId = layerId };
        var b = new ShapeObject { LayerId = layerId };
        doc.Objects.AddRange([a, b]);
        GroupService.Group([a, b]);

        // Removing b leaves a as a singleton in its group -> normalize should clear it
        doc.Objects.Remove(b);
        GroupService.NormalizeGroups(doc);

        Assert.Null(a.OutermostGroupId);
        Assert.Null(a.GroupIds);
    }

    [Fact]
    public void RemapGroupIds_GeneratesFreshIdsForClonesAndDropsSingletons()
    {
        var a = new ShapeObject();
        var b = new ShapeObject();
        var originalGroupId = GroupService.Group([a, b]);

        var clones = new SceneObject[] { a.Clone(), b.Clone() };
        GroupService.RemapGroupIds(clones);

        Assert.NotNull(clones[0].OutermostGroupId);
        Assert.Equal(clones[0].OutermostGroupId, clones[1].OutermostGroupId);
        Assert.NotEqual(originalGroupId, clones[0].OutermostGroupId);

        // Cloning only one member should drop its orphan group id
        var singleClone = new SceneObject[] { a.Clone() };
        GroupService.RemapGroupIds(singleClone);
        Assert.Null(singleClone[0].OutermostGroupId);
        Assert.Null(singleClone[0].GroupIds);
    }

    [Fact]
    public void GroupIds_RoundTripsThroughDocumentSerializer()
    {
        var doc = Document.CreateDefault();
        var layerId = doc.Layers[0].Id;

        var a = new ShapeObject { LayerId = layerId, Name = "A" };
        var b = new ShapeObject { LayerId = layerId, Name = "B" };
        var c = new ShapeObject { LayerId = layerId, Name = "C" };
        doc.Objects.AddRange([a, b, c]);

        var groupId = GroupService.Group([a, b]);
        var json = DocumentSerializer.Serialize(doc);
        var restored = DocumentSerializer.Deserialize(json);

        var restoredA = restored.Objects.Single(o => o.Name == "A");
        var restoredB = restored.Objects.Single(o => o.Name == "B");
        var restoredC = restored.Objects.Single(o => o.Name == "C");

        Assert.Equal(groupId, restoredA.OutermostGroupId);
        Assert.Equal(groupId, restoredB.OutermostGroupId);
        Assert.Null(restoredC.OutermostGroupId);
    }

    [Fact]
    public void DocumentGroup_UnifiesLayerCompactsZOrderAndIncludesHiddenGroupMembers()
    {
        var doc = Document.CreateDefault();
        var layer1 = doc.Layers[0];
        var layer2 = new Layer { Name = "圖層 2", Order = 1 };
        doc.Layers.Add(layer2);

        var a = new ShapeObject { Name = "A", LayerId = layer1.Id, ZIndex = 0 };
        var b = new ShapeObject { Name = "B", LayerId = layer1.Id, ZIndex = 1, IsVisible = false };
        var unrelated = new ShapeObject { Name = "U", LayerId = layer1.Id, ZIndex = 2 };
        var c = new ShapeObject { Name = "C", LayerId = layer2.Id, ZIndex = 0 };
        doc.Objects.AddRange([a, b, unrelated, c]);

        // Pre-group A and B (B is hidden)
        var inner = GroupService.Group(doc, [a, b], layer1.Id);
        Assert.NotNull(inner);

        // Select visible items [a, c] and group -> hidden member b must also be included in outer group
        var outer = GroupService.Group(doc, [a, c], layer1.Id);
        Assert.NotNull(outer);
        var (outerGroupId, members) = outer.Value;

        Assert.Equal(3, members.Count);
        Assert.Equal(outerGroupId, a.OutermostGroupId);
        Assert.Equal(outerGroupId, b.OutermostGroupId);
        Assert.Equal(outerGroupId, c.OutermostGroupId);
        Assert.All(members, m => Assert.Equal(layer1.Id, m.LayerId));

        // Group metadata should round-trip and be cleaned up on ungroup
        var info = doc.FindGroup(outerGroupId);
        Assert.NotNull(info);
        info.Name = "主角";
        info.Rotation = 90;

        var roundTripped = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(doc));
        var restoredInfo = roundTripped.FindGroup(outerGroupId);
        Assert.NotNull(restoredInfo);
        Assert.Equal("主角", restoredInfo.Name);
        Assert.Equal(90, restoredInfo.Rotation);

        Assert.True(GroupService.Ungroup(roundTripped, [roundTripped.Objects.First(o => o.Name == "A")]));
        Assert.Null(roundTripped.FindGroup(outerGroupId));
        Assert.Equal(inner.Value.GroupId, roundTripped.Objects.First(o => o.Name == "A").OutermostGroupId);
        Assert.Equal(inner.Value.GroupId, roundTripped.Objects.First(o => o.Name == "B").OutermostGroupId);
        Assert.Null(roundTripped.Objects.First(o => o.Name == "C").OutermostGroupId);
    }
}

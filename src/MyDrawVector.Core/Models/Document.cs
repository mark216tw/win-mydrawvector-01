using System.Text.Json.Serialization;

namespace MyDrawVector.Core.Models;

public sealed class Document
{
    public CanvasSettings Canvas { get; set; } = new();

    public List<Layer> Layers { get; set; } = [];

    public List<SceneObject> Objects { get; set; } = [];

    public List<AssetInfo> Assets { get; set; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<GroupInfo>? Groups { get; set; }

    public static Document CreateDefault()
    {
        var document = new Document
        {
            Canvas = new CanvasSettings(),
            Layers = [],
            Objects = [],
            Assets = [],
        };
        document.EnsureLayers();
        return document;
    }

    public void EnsureLayers()
    {
        Layers ??= [];
        Objects ??= [];
        Assets ??= [];

        if (Layers.Count == 0)
        {
            Layers.Add(new Layer { Name = "圖層 1", Order = 0 });
        }

        foreach (var layer in Layers)
        {
            if (string.IsNullOrWhiteSpace(layer.Id))
            {
                layer.Id = Guid.NewGuid().ToString("N");
            }

            if (string.IsNullOrWhiteSpace(layer.Name))
            {
                layer.Name = "圖層";
            }
        }

        NormalizeLayerOrders();

        var fallbackLayer = Layers.OrderBy(l => l.Order).First();
        var validIds = Layers.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var item in Objects)
        {
            if (string.IsNullOrWhiteSpace(item.LayerId) || !validIds.Contains(item.LayerId))
            {
                item.LayerId = fallbackLayer.Id;
            }
        }

        NormalizeZIndexes();
    }

    public Layer? FindLayer(string id)
    {
        return Layers.FirstOrDefault(l => l.Id == id);
    }

    public IEnumerable<SceneObject> OrderedObjects()
    {
        if (Objects.Count == 0)
        {
            return [];
        }

        var layerOrder = new Dictionary<string, int>(Layers.Count, StringComparer.Ordinal);
        foreach (var layer in Layers)
        {
            layerOrder[layer.Id] = layer.Order;
        }

        var ordered = new List<SceneObject>(Objects.Count);
        foreach (var item in Objects)
        {
            if (layerOrder.ContainsKey(item.LayerId))
            {
                ordered.Add(item);
            }
        }

        ordered.Sort((a, b) =>
        {
            var layerCmp = layerOrder[a.LayerId].CompareTo(layerOrder[b.LayerId]);
            return layerCmp != 0 ? layerCmp : a.ZIndex.CompareTo(b.ZIndex);
        });
        return ordered;
    }

    public IEnumerable<SceneObject> ObjectsInLayer(string layerId)
    {
        return Objects.Where(o => o.LayerId == layerId).OrderBy(o => o.ZIndex);
    }

    public SceneObject? FindObject(string id)
    {
        return Objects.FirstOrDefault(o => o.Id == id);
    }

    public int NextZIndex(string layerId)
    {
        var items = Objects.Where(o => o.LayerId == layerId).ToList();
        return items.Count == 0 ? 0 : items.Max(o => o.ZIndex) + 1;
    }

    public int CountObjects(string layerId)
    {
        return Objects.Count(o => o.LayerId == layerId);
    }

    public void NormalizeLayerOrders()
    {
        var index = 0;
        foreach (var layer in Layers.OrderBy(l => l.Order).ThenBy(l => l.Name).ToList())
        {
            layer.Order = index++;
        }
    }

    public void NormalizeZIndexes()
    {
        foreach (var layer in Layers)
        {
            var index = 0;
            foreach (var item in Objects.Where(o => o.LayerId == layer.Id).OrderBy(o => o.ZIndex).ToList())
            {
                item.ZIndex = index++;
            }
        }
    }

    public void AddAsset(AssetInfo asset)
    {
        if (!Assets.Any(a => a.Id == asset.Id))
        {
            Assets.Add(asset);
        }
    }

    public AssetInfo? FindAsset(string id)
    {
        return Assets.FirstOrDefault(a => a.Id == id);
    }

    public GroupInfo? FindGroup(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || Groups is null)
        {
            return null;
        }

        return Groups.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));
    }

    public GroupInfo GetOrCreateGroup(string groupId, string? name = null)
    {
        Groups ??= [];
        var existing = FindGroup(groupId);
        if (existing is not null)
        {
            if (string.IsNullOrWhiteSpace(existing.Name))
            {
                existing.Name = string.IsNullOrWhiteSpace(name) ? CreateDefaultGroupName() : name.Trim();
            }

            return existing;
        }

        var created = new GroupInfo
        {
            Id = groupId,
            Name = string.IsNullOrWhiteSpace(name) ? CreateDefaultGroupName() : name.Trim(),
        };
        Groups.Add(created);
        return created;
    }

    public string CreateDefaultGroupName()
    {
        var existing = (Groups ?? [])
            .Select(g => g.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var index = 1;
        while (existing.Contains($"群組 {index}"))
        {
            index++;
        }

        return $"群組 {index}";
    }

    public HashSet<string> GetReferencedAssetIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Objects)
        {
            if (item is ImageObject image && !string.IsNullOrWhiteSpace(image.AssetId))
            {
                ids.Add(image.AssetId);
            }
        }

        return ids;
    }
}

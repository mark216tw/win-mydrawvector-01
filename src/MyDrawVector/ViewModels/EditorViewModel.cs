using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MyDrawVector.Core.Editing;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.History;
using MyDrawVector.Core.Models;
using MyDrawVector.Core.Serialization;

namespace MyDrawVector.ViewModels;

public enum AlignKind
{
    Left,
    CenterX,
    Right,
    Top,
    CenterY,
    Bottom,
}

public sealed partial class EditorViewModel : ObservableObject
{
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(700);

    private Document _document = Document.CreateDefault();
    private string _statusText = "就緒";
    private bool _isDirty;
    private string? _currentFilePath;
    private int _selectionUpdateDepth;
    private bool _selectionDirty;

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        set => SetProperty(ref _isDirty, value);
    }

    public int ChangeVersion { get; private set; }

    public string? CurrentFilePath
    {
        get => _currentFilePath;
        set => SetProperty(ref _currentFilePath, value);
    }

    public EditorViewModel()
    {
        SyncCurrentLayer();
        Selection.CollectionChanged += (_, _) =>
        {
            if (_selectionUpdateDepth > 0)
            {
                _selectionDirty = true;
                return;
            }

            RaiseSelectionChanged();
        };
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(PrimarySelection));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanGroupSelection));
        OnPropertyChanged(nameof(CanUngroupSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BatchSelectionUpdate(Action update)
    {
        _selectionUpdateDepth++;
        try
        {
            update();
        }
        finally
        {
            _selectionUpdateDepth--;
            if (_selectionUpdateDepth == 0 && _selectionDirty)
            {
                _selectionDirty = false;
                RaiseSelectionChanged();
            }
        }
    }

    public string? CurrentLayerId { get; private set; }

    public Layer CurrentLayer =>
        _document.FindLayer(CurrentLayerId ?? string.Empty)
        ?? _document.Layers.OrderBy(l => l.Order).First();

    public int CurrentLayerObjectCount => _document.CountObjects(CurrentLayer.Id);

    public event EventHandler? DocumentChanged;

    public event EventHandler? SelectionChanged;

    public Document Document => _document;

    public UndoManager History { get; } = new();

    public ObservableCollection<SceneObject> Selection { get; } = [];

    public SceneObject? PrimarySelection => Selection.Count == 1 ? Selection[0] : null;

    public bool HasSelection => Selection.Count > 0;

    public bool CanGroupSelection => GroupService.CanGroup(Selection);

    public bool CanUngroupSelection => GroupService.CanUngroup(Selection);

    public string SelectionSummary
    {
        get
        {
            if (Selection.Count == 0)
            {
                return "未選取物件";
            }

            if (GroupService.GetSingleGroupId(Selection) is { } groupId)
            {
                var groupName = GroupService.GetGroupDisplayName(_document, groupId);
                return $"{groupName}（{Selection.Count} 個物件）";
            }

            return Selection.Count == 1
                ? Selection[0].Name
                : $"已選取 {Selection.Count} 個物件";
        }
    }

    public void NewDocument()
    {
        _document = Document.CreateDefault();
        CurrentFilePath = null;
        CurrentLayerId = null;
        SyncCurrentLayer();
        IsDirty = false;
        History.Clear();
        Selection.Clear();
        StatusText = "新文件";
        OnPropertyChanged(nameof(Document));
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetDocument(Document document, string? path, bool resetHistory)
    {
        _document = document;
        _document.EnsureLayers();
        CurrentFilePath = path;
        CurrentLayerId = null;
        SyncCurrentLayer();
        IsDirty = false;
        if (resetHistory)
        {
            History.Clear();
        }

        Selection.Clear();
        OnPropertyChanged(nameof(Document));
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void PushUndo(string? coalesceKey = null)
    {
        if (coalesceKey is not null && !History.ShouldPushCoalesced(coalesceKey, CoalesceWindow))
        {
            return;
        }

        var state = DocumentSerializer.SerializeCompact(_document);
        if (coalesceKey is null)
        {
            History.Push(state);
        }
        else
        {
            History.PushCoalesced(state, coalesceKey, CoalesceWindow);
        }
    }

    public bool Undo()
    {
        var selectionSnapshot = CaptureSelectionSnapshot();
        var state = History.Undo(DocumentSerializer.SerializeCompact(_document));
        if (state is null)
        {
            return false;
        }

        _document = DocumentSerializer.Deserialize(state);
        SyncCurrentLayer();
        RestoreSelection(selectionSnapshot);
        ChangeVersion++;
        IsDirty = true;
        StatusText = "已復原";
        OnPropertyChanged(nameof(Document));
        DocumentChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        var selectionSnapshot = CaptureSelectionSnapshot();
        var state = History.Redo(DocumentSerializer.SerializeCompact(_document));
        if (state is null)
        {
            return false;
        }

        _document = DocumentSerializer.Deserialize(state);
        SyncCurrentLayer();
        RestoreSelection(selectionSnapshot);
        ChangeVersion++;
        IsDirty = true;
        StatusText = "已重做";
        OnPropertyChanged(nameof(Document));
        DocumentChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private (List<string> ObjectIds, string? LayerId) CaptureSelectionSnapshot()
    {
        return (Selection.Select(item => item.Id).ToList(), CurrentLayerId);
    }

    private void RestoreSelection((List<string> ObjectIds, string? LayerId) snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.LayerId) &&
            _document.FindLayer(snapshot.LayerId) is not null)
        {
            CurrentLayerId = snapshot.LayerId;
            OnPropertyChanged(nameof(CurrentLayer));
            OnPropertyChanged(nameof(CurrentLayerObjectCount));
        }

        BatchSelectionUpdate(() =>
        {
            Selection.Clear();
            foreach (var id in snapshot.ObjectIds)
            {
                if (_document.Objects.FirstOrDefault(item => item.Id == id) is { } restored)
                {
                    Selection.Add(restored);
                }
            }
        });
    }

    public void AddObject(SceneObject sceneObject, bool select = true)
    {
        if (string.IsNullOrWhiteSpace(sceneObject.Name))
        {
            sceneObject.Name = CreateDefaultName(sceneObject);
        }

        sceneObject.LayerId = CurrentLayer.Id;
        sceneObject.ZIndex = _document.NextZIndex(CurrentLayer.Id);
        _document.Objects.Add(sceneObject);
        if (sceneObject is ImageObject image && _document.FindAsset(image.AssetId) is null)
        {
            // The window adds the asset metadata before calling this method.
        }

        if (select)
        {
            Select(sceneObject, additive: false);
        }

        MarkDirty();
    }

    public void RemoveSelection()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        foreach (var item in Selection.ToList())
        {
            _document.Objects.Remove(item);
        }

        Selection.Clear();
        GroupService.NormalizeGroups(_document);
        _document.NormalizeZIndexes();
        MarkDirty();
    }

    public List<SceneObject> CloneSelection()
    {
        return Selection.Select(o => o.Clone()).ToList();
    }

    public void DuplicateSelection()
    {
        if (Selection.Count == 0)
        {
            return;
        }

        var clones = CloneSelection();
        GroupService.RemapGroupIds(_document, clones);
        var clonePolygons = clones.OfType<PolygonObject>().ToList();
        VertexJointService.ApplyJointIdMap(clonePolygons, VertexJointService.CreateJointIdMap(clonePolygons));
        foreach (var clone in clones)
        {
            clone.Id = Guid.NewGuid().ToString("N");
            clone.Name = CreateDefaultName(clone);
            clone.Transform.CenterX += 12;
            clone.Transform.CenterY += 12;
            clone.LayerId = CurrentLayer.Id;
            clone.ZIndex = _document.NextZIndex(CurrentLayer.Id);
            _document.Objects.Add(clone);
        }

        BatchSelectionUpdate(() =>
        {
            Selection.Clear();
            foreach (var clone in clones)
            {
                Selection.Add(clone);
            }
        });

        MarkDirty();
    }

    public void PasteClones(IReadOnlyList<SceneObject> source)
    {
        if (source.Count == 0)
        {
            return;
        }

        var pasted = new List<SceneObject>();
        var pastedPolygons = source.OfType<PolygonObject>().ToList();
        var jointIdMap = VertexJointService.CreateJointIdMap(pastedPolygons);
        foreach (var item in source)
        {
            var clone = item.Clone();
            clone.Id = Guid.NewGuid().ToString("N");
            clone.Name = CreateDefaultName(clone);
            clone.Transform.CenterX += 16;
            clone.Transform.CenterY += 16;
            clone.LayerId = CurrentLayer.Id;
            clone.ZIndex = _document.NextZIndex(CurrentLayer.Id);
            if (clone is PolygonObject polygon)
            {
                VertexJointService.ApplyJointIdMap([polygon], jointIdMap);
            }

            _document.Objects.Add(clone);
            pasted.Add(clone);
        }

        GroupService.RemapGroupIds(_document, pasted);
        BatchSelectionUpdate(() =>
        {
            Selection.Clear();
            foreach (var item in pasted)
            {
                Selection.Add(item);
            }
        });

        MarkDirty();
    }

    public void BringForward()
    {
        foreach (var layer in SelectedLayers())
        {
            var units = BuildLayerUnits(layer.Id);
            for (var i = units.Count - 2; i >= 0; i--)
            {
                if (IsUnitSelected(units[i]) && !IsUnitSelected(units[i + 1]))
                {
                    (units[i], units[i + 1]) = (units[i + 1], units[i]);
                }
            }

            ApplyLayerZOrder(units.SelectMany(u => u).ToList());
        }

        _document.NormalizeZIndexes();
        MarkDirty();
    }

    public void SendBackward()
    {
        foreach (var layer in SelectedLayers())
        {
            var units = BuildLayerUnits(layer.Id);
            for (var i = 1; i < units.Count; i++)
            {
                if (IsUnitSelected(units[i]) && !IsUnitSelected(units[i - 1]))
                {
                    (units[i], units[i - 1]) = (units[i - 1], units[i]);
                }
            }

            ApplyLayerZOrder(units.SelectMany(u => u).ToList());
        }

        _document.NormalizeZIndexes();
        MarkDirty();
    }

    public void BringToFront()
    {
        foreach (var layer in SelectedLayers())
        {
            var units = BuildLayerUnits(layer.Id);
            var ordered = units
                .Where(u => !IsUnitSelected(u))
                .Concat(units.Where(IsUnitSelected))
                .SelectMany(u => u)
                .ToList();
            ApplyLayerZOrder(ordered);
        }

        _document.NormalizeZIndexes();
        MarkDirty();
    }

    public void SendToBack()
    {
        foreach (var layer in SelectedLayers())
        {
            var units = BuildLayerUnits(layer.Id);
            var ordered = units
                .Where(IsUnitSelected)
                .Concat(units.Where(u => !IsUnitSelected(u)))
                .SelectMany(u => u)
                .ToList();
            ApplyLayerZOrder(ordered);
        }

        _document.NormalizeZIndexes();
        MarkDirty();
    }

    private List<List<SceneObject>> BuildLayerUnits(string layerId)
    {
        var ordered = _document.ObjectsInLayer(layerId).ToList();
        var units = new List<List<SceneObject>>();
        var groupBuckets = new Dictionary<string, List<SceneObject>>(StringComparer.Ordinal);

        foreach (var item in ordered)
        {
            var groupId = item.OutermostGroupId;
            if (string.IsNullOrWhiteSpace(groupId))
            {
                units.Add([item]);
                continue;
            }

            if (!groupBuckets.TryGetValue(groupId, out var bucket))
            {
                bucket = [];
                groupBuckets[groupId] = bucket;
                units.Add(bucket);
            }

            bucket.Add(item);
        }

        return units;
    }

    private bool IsUnitSelected(List<SceneObject> unit)
    {
        return unit.Any(Selection.Contains);
    }

    private IEnumerable<Layer> SelectedLayers()
    {
        return Selection
            .Select(o => o.LayerId)
            .Distinct()
            .Select(id => _document.FindLayer(id))
            .Where(l => l is not null)
            .Cast<Layer>();
    }

    private static void ApplyLayerZOrder(IReadOnlyList<SceneObject> ordered)
    {
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].ZIndex = i;
        }
    }

    public void SetCurrentLayer(Layer layer)
    {
        CurrentLayerId = layer.Id;
        OnPropertyChanged(nameof(CurrentLayer));
        OnPropertyChanged(nameof(CurrentLayerObjectCount));
    }

    public void SelectLayer(Layer layer)
    {
        SetCurrentLayer(layer);
        Selection.Clear();
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    public Layer AddLayer(string name)
    {
        var current = CurrentLayer;
        var order = current.Order + 1;
        foreach (var layer in _document.Layers.Where(l => l.Order >= order))
        {
            layer.Order++;
        }

        var newLayer = new Layer
        {
            Name = MakeUniqueLayerName(string.IsNullOrWhiteSpace(name) ? "圖層" : name.Trim()),
            Order = order,
        };
        _document.Layers.Add(newLayer);
        _document.NormalizeLayerOrders();
        CurrentLayerId = newLayer.Id;
        Selection.Clear();
        OnPropertyChanged(nameof(CurrentLayer));
        OnPropertyChanged(nameof(CurrentLayerObjectCount));
        MarkDirty();
        return newLayer;
    }

    public bool RenameLayer(Layer layer, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        layer.Name = MakeUniqueLayerName(name.Trim(), layer);
        MarkDirty();
        return true;
    }

    public bool DeleteLayer(Layer layer)
    {
        if (_document.Layers.Count <= 1)
        {
            return false;
        }

        var ordered = _document.Layers.OrderBy(l => l.Order).ToList();
        var index = ordered.IndexOf(layer);
        _document.Objects.RemoveAll(o => o.LayerId == layer.Id);
        _document.Layers.Remove(layer);
        GroupService.NormalizeGroups(_document);
        _document.NormalizeLayerOrders();
        _document.NormalizeZIndexes();
        Selection.Clear();

        if (string.Equals(CurrentLayerId, layer.Id, StringComparison.Ordinal))
        {
            var remaining = _document.Layers.OrderBy(l => l.Order).ToList();
            CurrentLayerId = remaining[Math.Clamp(index, 0, remaining.Count - 1)].Id;
        }

        OnPropertyChanged(nameof(CurrentLayer));
        OnPropertyChanged(nameof(CurrentLayerObjectCount));
        MarkDirty();
        return true;
    }

    public void ToggleLayerVisibility(Layer layer)
    {
        layer.IsVisible = !layer.IsVisible;
        if (!layer.IsVisible)
        {
            Selection.Clear();
        }

        MarkDirty();
    }

    public void ToggleLayerLock(Layer layer)
    {
        layer.IsLocked = !layer.IsLocked;
        if (layer.IsLocked)
        {
            Selection.Clear();
        }

        MarkDirty();
    }

    public void MoveLayer(Layer layer, bool up)
    {
        var ordered = _document.Layers.OrderBy(l => l.Order).ToList();
        var index = ordered.IndexOf(layer);
        var target = up ? index + 1 : index - 1;
        if (target < 0 || target >= ordered.Count)
        {
            return;
        }

        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Order = i;
        }

        MarkDirty();
    }

    private string MakeUniqueLayerName(string baseName, Layer? except = null)
    {
        var name = baseName;
        var index = 2;
        while (_document.Layers.Any(l => l != except && string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = $"{baseName} ({index++})";
        }

        return name;
    }

    private void SyncCurrentLayer()
    {
        if (string.IsNullOrWhiteSpace(CurrentLayerId) ||
            _document.FindLayer(CurrentLayerId) is null)
        {
            CurrentLayerId = _document.Layers.OrderBy(l => l.Order).First().Id;
        }

        OnPropertyChanged(nameof(CurrentLayer));
        OnPropertyChanged(nameof(CurrentLayerObjectCount));
    }

    public void AlignSelection(AlignKind kind)
    {
        if (Selection.Count == 0)
        {
            return;
        }

        var units = BuildSelectionUnits();
        var reference = units.Count == 1
            ? new RectD(0, 0, _document.Canvas.Width, _document.Canvas.Height)
            : GetSelectionBounds();

        var movedPolygons = Selection.OfType<PolygonObject>().ToList();
        foreach (var unit in units)
        {
            var bounds = ComputeBounds(unit);
            var dx = 0.0;
            var dy = 0.0;
            switch (kind)
            {
                case AlignKind.Left:
                    dx = reference.X - bounds.X;
                    break;
                case AlignKind.CenterX:
                    dx = reference.CenterX - bounds.CenterX;
                    break;
                case AlignKind.Right:
                    dx = reference.Right - bounds.Right;
                    break;
                case AlignKind.Top:
                    dy = reference.Y - bounds.Y;
                    break;
                case AlignKind.CenterY:
                    dy = reference.CenterY - bounds.CenterY;
                    break;
                case AlignKind.Bottom:
                    dy = reference.Bottom - bounds.Bottom;
                    break;
            }

            if (dx == 0 && dy == 0)
            {
                continue;
            }

            foreach (var item in unit)
            {
                item.Transform.CenterX += dx;
                item.Transform.CenterY += dy;
            }
        }

        VertexJointService.TranslateJointPartners(_document, movedPolygons);
        MarkDirty();
    }

    private List<List<SceneObject>> BuildSelectionUnits()
    {
        var units = new List<List<SceneObject>>();
        var groupBuckets = new Dictionary<string, List<SceneObject>>(StringComparer.Ordinal);
        foreach (var item in Selection)
        {
            var groupId = item.OutermostGroupId;
            if (string.IsNullOrWhiteSpace(groupId))
            {
                units.Add([item]);
                continue;
            }

            if (!groupBuckets.TryGetValue(groupId, out var bucket))
            {
                bucket = [];
                groupBuckets[groupId] = bucket;
                units.Add(bucket);
            }

            bucket.Add(item);
        }

        return units;
    }

    private static RectD ComputeBounds(IReadOnlyList<SceneObject> items)
    {
        var visible = items.Where(o => o.IsVisible).ToList();
        var targets = visible.Count > 0 ? visible : items;
        var bounds = targets.Select(o => o.WorldBounds).ToList();
        var minX = bounds.Min(b => b.X);
        var minY = bounds.Min(b => b.Y);
        var maxX = bounds.Max(b => b.Right);
        var maxY = bounds.Max(b => b.Bottom);
        return new RectD(minX, minY, maxX - minX, maxY - minY);
    }

    public RectD GetSelectionBounds()
    {
        if (Selection.Count == 0)
        {
            return new RectD(0, 0, 0, 0);
        }

        return ComputeBounds(Selection);
    }

    public bool GroupSelection()
    {
        var result = GroupService.Group(_document, Selection, CurrentLayer.Id);
        if (result is null)
        {
            return false;
        }

        var (groupId, members) = result.Value;
        var targetLayer = _document.FindLayer(members[0].LayerId);
        if (targetLayer is not null)
        {
            SetCurrentLayer(targetLayer);
        }

        var selectable = GroupService.GetAllGroupMembers(_document, groupId)
            .Where(item => item.IsVisible && !item.IsLocked)
            .ToList();
        BatchSelectionUpdate(() =>
        {
            Selection.Clear();
            foreach (var item in selectable)
            {
                Selection.Add(item);
            }
        });

        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(CanGroupSelection));
        OnPropertyChanged(nameof(CanUngroupSelection));
        OnPropertyChanged(nameof(CurrentLayerObjectCount));
        MarkDirty();
        return true;
    }

    public bool UngroupSelection()
    {
        if (!GroupService.Ungroup(_document, Selection))
        {
            return false;
        }

        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(CanGroupSelection));
        OnPropertyChanged(nameof(CanUngroupSelection));
        MarkDirty();
        return true;
    }

    public void SelectGroup(string groupId)
    {
        var members = GroupService.GetAllGroupMembers(_document, groupId)
            .Where(item =>
            {
                var layer = _document.FindLayer(item.LayerId);
                return item.IsVisible && !item.IsLocked && layer is not null && layer.IsVisible && !layer.IsLocked;
            })
            .ToList();

        BatchSelectionUpdate(() =>
        {
            Selection.Clear();
            foreach (var member in members)
            {
                Selection.Add(member);
            }
        });
    }

    public void ToggleGroupVisibility(string groupId)
    {
        var members = GroupService.GetAllGroupMembers(_document, groupId);
        if (members.Count == 0)
        {
            return;
        }

        var nextVisible = !members.Any(m => m.IsVisible);
        foreach (var member in members)
        {
            member.IsVisible = nextVisible;
        }

        if (!nextVisible)
        {
            BatchSelectionUpdate(() =>
            {
                foreach (var member in members)
                {
                    Selection.Remove(member);
                }
            });
        }

        MarkDirty();
    }

    public void ToggleGroupLock(string groupId)
    {
        var members = GroupService.GetAllGroupMembers(_document, groupId);
        if (members.Count == 0)
        {
            return;
        }

        var nextLocked = !members.All(m => m.IsLocked);
        foreach (var member in members)
        {
            member.IsLocked = nextLocked;
        }

        if (nextLocked)
        {
            BatchSelectionUpdate(() =>
            {
                foreach (var member in members)
                {
                    Selection.Remove(member);
                }
            });
        }

        MarkDirty();
    }

    public bool RenameGroup(string groupId, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var info = _document.GetOrCreateGroup(groupId);
        info.Name = name.Trim();
        OnPropertyChanged(nameof(SelectionSummary));
        MarkDirty();
        return true;
    }

    public void Select(SceneObject? sceneObject, bool additive)
    {
        if (sceneObject is null)
        {
            if (!additive)
            {
                Selection.Clear();
            }

            return;
        }

        var members = GroupService.GetSelectableGroupMembers(_document, sceneObject);
        BatchSelectionUpdate(() =>
        {
            if (additive)
            {
                if (Selection.Contains(sceneObject))
                {
                    foreach (var member in members)
                    {
                        Selection.Remove(member);
                    }
                }
                else
                {
                    foreach (var member in members)
                    {
                        if (!Selection.Contains(member))
                        {
                            Selection.Add(member);
                        }
                    }
                }

                return;
            }

            Selection.Clear();
            foreach (var member in members)
            {
                Selection.Add(member);
            }
        });
    }

    public void SelectMany(IEnumerable<SceneObject> objects)
    {
        var expanded = GroupService.ExpandSelectionToGroups(_document, objects);
        BatchSelectionUpdate(() =>
        {
            Selection.Clear();
            foreach (var item in expanded)
            {
                Selection.Add(item);
            }
        });
    }

    public void ClearSelection()
    {
        Selection.Clear();
    }

    public void MarkDirty()
    {
        ChangeVersion++;
        IsDirty = true;
        OnPropertyChanged(nameof(Document));
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void NotifyChanged()
    {
        OnPropertyChanged(nameof(Document));
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetStatus(string text)
    {
        StatusText = text;
    }

    public string CreateDefaultName(SceneObject sceneObject)
    {
        var prefix = sceneObject switch
        {
            ShapeObject shape => shape.Kind switch
            {
                ShapeKind.Rectangle or ShapeKind.RoundedRectangle => "矩形",
                ShapeKind.Ellipse => "橢圓",
                ShapeKind.Line => "直線",
                ShapeKind.Arrow => "箭頭",
                ShapeKind.Triangle => "三角形",
                ShapeKind.Diamond => "菱形",
                ShapeKind.Pentagon => "五邊形",
                ShapeKind.Hexagon => "六邊形",
                ShapeKind.Star => "星形",
                ShapeKind.SpeechBubble => "對話框",
                _ => "圖形",
            },
            TextObject => "文字",
            ImageObject => "圖片",
            PathObject => "筆畫",
            _ => "物件",
        };

        var index = 1;
        var existing = _document.Objects.Select(o => o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        while (existing.Contains($"{prefix} {index}"))
        {
            index++;
        }

        return $"{prefix} {index}";
    }
}

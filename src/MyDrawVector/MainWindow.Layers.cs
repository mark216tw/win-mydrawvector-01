using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.ApplicationModel.Resources;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using MyDrawVector.Core.Editing;
using MyDrawVector.Core.Export;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using MyDrawVector.Core.Serialization;
using MyDrawVector.Controls;
using MyDrawVector.Helpers;
using MyDrawVector.Services;
using MyDrawVector.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using PlatformFileOpenPicker = Microsoft.Windows.Storage.Pickers.FileOpenPicker;
using PlatformFileSavePicker = Microsoft.Windows.Storage.Pickers.FileSavePicker;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;
using IOPath = System.IO.Path;
using PointD = MyDrawVector.Core.Models.PointD;
using ColorHelper = MyDrawVector.Helpers.ColorHelper;

namespace MyDrawVector;


public sealed partial class MainWindow
{
    private List<ObjectListItem> BuildObjectListItems(string layerId)
    {
        var ordered = _viewModel.Document.ObjectsInLayer(layerId).Reverse().ToList();
        var items = new List<ObjectListItem>();
        var seenGroups = new HashSet<string>(StringComparer.Ordinal);

        foreach (var obj in ordered)
        {
            var groupId = obj.OutermostGroupId;
            if (string.IsNullOrWhiteSpace(groupId))
            {
                items.Add(new ObjectListItem(
                    Key: $"obj:{obj.Id}",
                    Name: obj.Name,
                    IsVisible: obj.IsVisible,
                    IsLocked: obj.IsLocked,
                    IsGroup: false,
                    GroupId: null,
                    ObjectId: obj.Id,
                    MemberCount: 1));
                continue;
            }

            if (!seenGroups.Add(groupId))
            {
                continue;
            }

            var members = GroupService.GetAllGroupMembers(_viewModel.Document, groupId);
            if (members.Count == 0)
            {
                members = [obj];
            }

            items.Add(new ObjectListItem(
                Key: $"grp:{groupId}",
                Name: GroupService.GetGroupDisplayName(_viewModel.Document, groupId),
                IsVisible: members.Any(m => m.IsVisible),
                IsLocked: members.All(m => m.IsLocked),
                IsGroup: true,
                GroupId: groupId,
                ObjectId: null,
                MemberCount: members.Count));
        }

        return items;
    }

    private Layer? GetSelectedLayer()
    {
        return LayersList.SelectedItem is LayerListItem item
            ? _viewModel.Document.FindLayer(item.Id)
            : null;
    }

    private void LayersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingInspector)
        {
            return;
        }

        if (GetSelectedLayer() is { } layer &&
            !string.Equals(layer.Id, _viewModel.CurrentLayerId, StringComparison.Ordinal))
        {
            _viewModel.SelectLayer(layer);
        }
    }

    private void ObjectsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingInspector)
        {
            return;
        }

        if (ObjectsList.SelectedItem is not ObjectListItem row)
        {
            return;
        }

        if (row.IsGroup && row.GroupId is { } groupId)
        {
            if (string.Equals(GroupService.GetSingleGroupId(_viewModel.Selection), groupId, StringComparison.Ordinal))
            {
                return;
            }

            var layer = _viewModel.CurrentLayer;
            if (layer.IsLocked || !layer.IsVisible)
            {
                _viewModel.SetStatus("目前圖層已鎖定或隱藏，請先解除");
                return;
            }

            _suppressInspectorAutoSwitch = true;
            try
            {
                _viewModel.SelectGroup(groupId);
            }
            finally
            {
                _suppressInspectorAutoSwitch = false;
            }

            RenderOverlay();
            return;
        }

        if (row.ObjectId is { } objectId &&
            _viewModel.Document.FindObject(objectId) is { } sceneObject)
        {
            if (_viewModel.Selection.Count == 1 && ReferenceEquals(_viewModel.Selection[0], sceneObject))
            {
                return;
            }

            var layer = _viewModel.Document.FindLayer(sceneObject.LayerId);
            if (layer is null || layer.IsLocked || !layer.IsVisible)
            {
                _viewModel.SetStatus("目前圖層已鎖定或隱藏，請先解除");
                return;
            }

            _suppressInspectorAutoSwitch = true;
            try
            {
                _viewModel.Select(sceneObject, additive: false);
            }
            finally
            {
                _suppressInspectorAutoSwitch = false;
            }

            RenderOverlay();
        }
    }

    private async void AddLayer_Click(object sender, RoutedEventArgs e)
    {
        var input = new TextBox
        {
            Text = $"圖層 {_viewModel.Document.Layers.Count + 1}",
            MinWidth = 280,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = CurrentDialogTheme,
            Title = "新增圖層",
            PrimaryButtonText = "新增",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = input,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            _viewModel.PushUndo();
            _viewModel.AddLayer(input.Text);
        }
    }

    private async void RenameLayer_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedLayer() is not { } layer)
        {
            return;
        }

        var editor = new TextBox { Text = layer.Name, MinWidth = 280 };
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = CurrentDialogTheme,
            Title = "重新命名圖層",
            PrimaryButtonText = "確定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = editor,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            _viewModel.PushUndo();
            if (!_viewModel.RenameLayer(layer, editor.Text))
            {
                _viewModel.SetStatus("圖層名稱不能空白");
            }
        }
    }

    private async void DeleteLayer_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedLayer() is not { } layer)
        {
            return;
        }

        if (_viewModel.Document.Layers.Count <= 1)
        {
            _viewModel.SetStatus("至少保留一個圖層");
            return;
        }

        var count = _viewModel.Document.CountObjects(layer.Id);
        if (count > 0)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = CurrentDialogTheme,
                Title = "刪除圖層",
                Content = $"圖層「{layer.Name}」內有 {count} 個物件，刪除圖層會一併刪除這些物件。要繼續嗎？",
                PrimaryButtonText = "刪除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        _viewModel.PushUndo();
        _viewModel.DeleteLayer(layer);
    }

    private void LayerUp_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedLayer() is { } layer)
        {
            _viewModel.PushUndo();
            _viewModel.MoveLayer(layer, up: true);
        }
    }

    private void LayerDown_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedLayer() is { } layer)
        {
            _viewModel.PushUndo();
            _viewModel.MoveLayer(layer, up: false);
        }
    }

    private void ToggleCurrentLayerVisibility_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PushUndo();
        _viewModel.ToggleLayerVisibility(_viewModel.CurrentLayer);
    }

    private void ToggleCurrentLayerLock_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PushUndo();
        _viewModel.ToggleLayerLock(_viewModel.CurrentLayer);
    }

    private void ToggleObjectVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (ObjectsList.SelectedItem is ObjectListItem row)
        {
            ToggleObjectRowVisibility(row);
        }
    }

    private void ToggleObjectLock_Click(object sender, RoutedEventArgs e)
    {
        if (ObjectsList.SelectedItem is ObjectListItem row)
        {
            ToggleObjectRowLock(row);
        }
    }

    private void ObjectRowVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ObjectListItem row })
        {
            ToggleObjectRowVisibility(row);
        }
    }

    private void ObjectRowLock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ObjectListItem row })
        {
            ToggleObjectRowLock(row);
        }
    }

    private void ToggleObjectRowVisibility(ObjectListItem row)
    {
        if (row.IsGroup && row.GroupId is { } groupId)
        {
            _viewModel.PushUndo();
            _viewModel.ToggleGroupVisibility(groupId);
            return;
        }

        if (row.ObjectId is { } objectId &&
            _viewModel.Document.FindObject(objectId) is { } sceneObject)
        {
            ToggleObjectVisibility(sceneObject);
        }
    }

    private void ToggleObjectRowLock(ObjectListItem row)
    {
        if (row.IsGroup && row.GroupId is { } groupId)
        {
            _viewModel.PushUndo();
            _viewModel.ToggleGroupLock(groupId);
            return;
        }

        if (row.ObjectId is { } objectId &&
            _viewModel.Document.FindObject(objectId) is { } sceneObject)
        {
            ToggleObjectLock(sceneObject);
        }
    }

    private void ToggleObjectVisibility(SceneObject sceneObject)
    {
        _viewModel.PushUndo();
        sceneObject.IsVisible = !sceneObject.IsVisible;
        if (!sceneObject.IsVisible)
        {
            _viewModel.Selection.Remove(sceneObject);
        }

        _viewModel.MarkDirty();
    }

    private void ToggleObjectLock(SceneObject sceneObject)
    {
        _viewModel.PushUndo();
        sceneObject.IsLocked = !sceneObject.IsLocked;
        if (sceneObject.IsLocked)
        {
            _viewModel.Selection.Remove(sceneObject);
        }

        _viewModel.MarkDirty();
    }

    private void LayerRowVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LayerListItem item } &&
            _viewModel.Document.FindLayer(item.Id) is { } layer)
        {
            _viewModel.PushUndo();
            _viewModel.ToggleLayerVisibility(layer);
        }
    }

    private void LayerRowLock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LayerListItem item } &&
            _viewModel.Document.FindLayer(item.Id) is { } layer)
        {
            _viewModel.PushUndo();
            _viewModel.ToggleLayerLock(layer);
        }
    }

    private async void RenameObject_Click(object sender, RoutedEventArgs e)
    {
        if (ObjectsList.SelectedItem is not ObjectListItem row)
        {
            return;
        }

        if (row.IsGroup && row.GroupId is { } groupId)
        {
            var groupEditor = new TextBox { Text = row.Name, MinWidth = 280 };
            var groupDialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = CurrentDialogTheme,
                Title = "重新命名群組",
                PrimaryButtonText = "確定",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                Content = groupEditor,
            };

            if (await groupDialog.ShowAsync() == ContentDialogResult.Primary &&
                !string.IsNullOrWhiteSpace(groupEditor.Text) &&
                groupEditor.Text.Trim() != row.Name)
            {
                _viewModel.PushUndo();
                _viewModel.RenameGroup(groupId, groupEditor.Text);
            }

            return;
        }

        if (row.ObjectId is not { } objectId ||
            _viewModel.Document.FindObject(objectId) is not { } sceneObject)
        {
            return;
        }

        var editor = new TextBox { Text = sceneObject.Name, MinWidth = 280 };
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = CurrentDialogTheme,
            Title = "重新命名物件",
            PrimaryButtonText = "確定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = editor,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
            !string.IsNullOrWhiteSpace(editor.Text) &&
            editor.Text != sceneObject.Name)
        {
            _viewModel.PushUndo();
            sceneObject.Name = editor.Text.Trim();
            _viewModel.MarkDirty();
        }
    }

}

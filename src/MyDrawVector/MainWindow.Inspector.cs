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
    // ---------------------------------------------------------------- inspector

    private const string MixedValuePlaceholder = "多個值";

    private static Brush CreateColorSwatchBrush(PropertyState<string> state)
    {
        if (!state.IsMixed)
        {
            return ColorHelper.Brush(state.Value);
        }

        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        brush.GradientStops.Add(new GradientStop { Color = ColorHelper.FromHex(state.Value), Offset = 0.45 });
        brush.GradientStops.Add(new GradientStop { Color = ColorHelper.FromHex(state.SecondaryValue ?? state.Value), Offset = 0.55 });
        return brush;
    }

    private static void SetNumericField(NumericField field, PropertyState<double> state)
    {
        if (state.IsMixed)
        {
            field.Value = double.NaN;
            field.PlaceholderText = MixedValuePlaceholder;
        }
        else
        {
            field.PlaceholderText = string.Empty;
            field.Value = state.Value;
        }
    }

    private static void SetDashCombo(ComboBox combo, PropertyState<string> state)
    {
        if (state.IsMixed)
        {
            combo.PlaceholderText = MixedValuePlaceholder;
            combo.SelectedIndex = -1;
        }
        else
        {
            combo.PlaceholderText = string.Empty;
            combo.SelectedIndex = state.Value switch
            {
                "dash" => 1,
                "dot" => 2,
                _ => 0,
            };
        }
    }

    private static bool? ToToggleState(PropertyState<bool> state)
    {
        return state.IsMixed ? null : state.Value;
    }

    private void UpdateInspector()
    {
        var inspectorOffset = InspectorScroll.VerticalOffset;
        _isApplyingInspector = true;
        _colorGuardUntil = DateTime.UtcNow.AddMilliseconds(300);
        try
        {
            var selection = _viewModel.Selection;
            var summary = SelectionPropertyService.Summarize(selection);
            var hasSelection = summary.HasSelection;
            ShowGridToggle.IsOn = _settings.Current.ShowGrid;
            SnapToGridToggle.IsOn = _settings.Current.SnapToGrid;
            AutoSelectToolToggle.IsOn = _settings.Current.AutoSelectToolOnObjectClick;
            CanvasSizeCombo.SelectedIndex = _viewModel.Document.Canvas.Preset switch
            {
                "A4-portrait" => 1,
                "A3-landscape" => 2,
                "Letter-landscape" => 3,
                "16-9" => 4,
                _ => 0,
            };
            UpdateCanvasBackgroundSelection();

            var primary = selection.Count == 1 ? selection[0] : null;
            var showShapeSection = summary.HasCommonStroke && !summary.HasCommonPathOnly;

            ObjectSection.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            var showGroupSection = selection.Count >= 2 || _viewModel.CanUngroupSelection;
            GroupSection.Visibility = showGroupSection ? Visibility.Visible : Visibility.Collapsed;
            GroupButton.IsEnabled = _viewModel.CanGroupSelection;
            UngroupButton.IsEnabled = _viewModel.CanUngroupSelection;
            OpacitySection.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
            OpacitySlider.IsEnabled = hasSelection;
            ShapeSection.Visibility = showShapeSection ? Visibility.Visible : Visibility.Collapsed;
            PolygonEditPanel.Visibility = summary.HasCommonPolygon ? Visibility.Visible : Visibility.Collapsed;
            PencilSection.Visibility = summary.HasCommonPathOnly ? Visibility.Visible : Visibility.Collapsed;
            TextSection.Visibility = summary.HasCommonText ? Visibility.Visible : Visibility.Collapsed;
            ImageSection.Visibility = summary.IsSingleImage ? Visibility.Visible : Visibility.Collapsed;

            if (!hasSelection)
            {
                NoSelectionText.Text = "選取物件後可調整位置、大小、旋轉與樣式。";
                NoSelectionText.Visibility = Visibility.Visible;
            }
            else
            {
                if (summary.IsMultiSelection)
                {
                    var singleGroupId = GroupService.GetSingleGroupId(selection);
                    NoSelectionText.Text = singleGroupId is not null
                        ? $"已選取「{GroupService.GetGroupDisplayName(_viewModel.Document, singleGroupId)}」（{summary.Count} 個物件）"
                        : $"已選取 {summary.Count} 個物件（顯示共用屬性）";
                    NoSelectionText.Visibility = Visibility.Visible;
                }
                else
                {
                    NoSelectionText.Text = "選取物件後可調整位置、大小、旋轉與樣式。";
                    NoSelectionText.Visibility = Visibility.Collapsed;
                }

                OpacitySlider.Value = Math.Clamp(summary.Opacity.Value, 0, 1);
                OpacityValueText.Text = summary.Opacity.IsMixed
                    ? MixedValuePlaceholder
                    : $"{Math.Round(summary.Opacity.Value * 100):0}%";

                if (showShapeSection)
                {
                    ShapeSectionHeader.Text = summary.HasCommonFill ? "圖形樣式" : "線條樣式";
                    FillColorButton.Visibility = summary.HasCommonFill ? Visibility.Visible : Visibility.Collapsed;
                    Grid.SetColumn(StrokeColorButton, summary.HasCommonFill ? 1 : 0);
                    Grid.SetColumnSpan(StrokeColorButton, summary.HasCommonFill ? 1 : 2);
                    ShapeToggleRow.Visibility = summary.HasCommonStrokeToggle ? Visibility.Visible : Visibility.Collapsed;
                    FillEnabledToggle.Visibility = summary.HasCommonFill ? Visibility.Visible : Visibility.Collapsed;
                    StrokeEnabledToggle.Visibility = summary.HasCommonStrokeToggle ? Visibility.Visible : Visibility.Collapsed;
                    Grid.SetColumn(StrokeEnabledToggle, summary.HasCommonFill ? 1 : 0);
                    Grid.SetColumnSpan(StrokeEnabledToggle, summary.HasCommonFill ? 1 : 2);
                    StrokeWidthBox.Minimum = summary.HasCommonStrokeToggle ? 0 : 1;

                    if (summary.HasCommonFill)
                    {
                        FillColorButton.SelectedColor = ColorHelper.FromHex(summary.Fill.Value);
                        FillColorButton.SwatchBrush = CreateColorSwatchBrush(summary.Fill);
                        FillEnabledToggle.IsChecked = ToToggleState(summary.IsFilled);
                        FillColorButton.IsEnabled = summary.AnyFilled;
                        FillColorButton.SwatchOpacity = summary.AnyFilled ? 1 : 0.35;
                    }

                    StrokeColorButton.SelectedColor = ColorHelper.FromHex(summary.Stroke.Value);
                    StrokeColorButton.SwatchBrush = CreateColorSwatchBrush(summary.Stroke);
                    StrokeEnabledToggle.IsChecked = ToToggleState(summary.IsStroked);
                    StrokeColorButton.IsEnabled = summary.AnyStroked;
                    StrokeColorButton.SwatchOpacity = summary.AnyStroked ? 1 : 0.35;
                    SetNumericField(StrokeWidthBox, summary.StrokeWidth);
                    SetDashCombo(DashCombo, summary.Dash);

                    CornerRadiusBox.Visibility = summary.HasCommonCornerRadius
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    if (summary.HasCommonCornerRadius)
                    {
                        SetNumericField(CornerRadiusBox, summary.CornerRadius);
                    }

                    if (summary.HasCommonPolygon)
                    {
                        var isSinglePolygon = !summary.IsMultiSelection;
                        PolygonSingleActionsRow.Visibility = isSinglePolygon ? Visibility.Visible : Visibility.Collapsed;
                        EditVerticesToggle.Visibility = isSinglePolygon ? Visibility.Visible : Visibility.Collapsed;
                        UnweldVertexButton.Visibility = isSinglePolygon ? Visibility.Visible : Visibility.Collapsed;
                        PolygonEditHint.Visibility = isSinglePolygon ? Visibility.Visible : Visibility.Collapsed;
                        if (isSinglePolygon && selection[0] is PolygonObject singlePolygon)
                        {
                            EditVerticesToggle.IsChecked = ReferenceEquals(_editingPolygon, singlePolygon);
                        }

                        PolygonSmoothnessPanel.Visibility = summary.HasSmoothPolygonVertices
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                        if (summary.HasSmoothPolygonVertices)
                        {
                            var smoothnessPercent = Math.Clamp(Math.Round(summary.PolygonSmoothness.Value * 100), 0, 100);
                            PolygonSmoothnessSlider.Value = smoothnessPercent;
                            PolygonSmoothnessValueText.Text = summary.PolygonSmoothness.IsMixed
                                ? MixedValuePlaceholder
                                : $"{smoothnessPercent:0}%";
                        }
                    }
                }

                if (summary.HasCommonPathOnly)
                {
                    PencilColorButton.SelectedColor = ColorHelper.FromHex(summary.Stroke.Value);
                    PencilColorButton.SwatchBrush = CreateColorSwatchBrush(summary.Stroke);
                    SetNumericField(PencilWidthBox, summary.StrokeWidth);
                    SetDashCombo(PencilDashCombo, summary.Dash);
                }

                if (summary.HasCommonText)
                {
                    var addedFont = false;
                    foreach (var textItem in selection.OfType<TextObject>())
                    {
                        if (!_fonts.Any(f => string.Equals(f.FamilyName, textItem.FontFamily, StringComparison.OrdinalIgnoreCase)))
                        {
                            _fonts.Add(new FontOption(textItem.FontFamily, FontOption.GetDisplayName(textItem.FontFamily)));
                            addedFont = true;
                        }
                    }

                    if (addedFont)
                    {
                        FontFamilyCombo.ItemsSource = null;
                        FontFamilyCombo.ItemsSource = _fonts;
                    }

                    if (summary.FontFamily.IsMixed)
                    {
                        FontFamilyCombo.PlaceholderText = MixedValuePlaceholder;
                        FontFamilyCombo.SelectedIndex = -1;
                    }
                    else
                    {
                        FontFamilyCombo.PlaceholderText = string.Empty;
                        FontFamilyCombo.SelectedItem = _fonts.FirstOrDefault(
                            font => string.Equals(font.FamilyName, summary.FontFamily.Value, StringComparison.OrdinalIgnoreCase));
                    }

                    SetNumericField(FontSizeBox, summary.FontSize);
                    if (summary.FontWeight.IsMixed)
                    {
                        FontWeightCombo.PlaceholderText = MixedValuePlaceholder;
                        FontWeightCombo.SelectedIndex = -1;
                    }
                    else
                    {
                        FontWeightCombo.PlaceholderText = string.Empty;
                        FontWeightCombo.SelectedIndex = GetFontWeightIndex(summary.FontWeight.Value);
                    }

                    TextColorButton.SelectedColor = ColorHelper.FromHex(summary.TextColor.Value);
                    TextColorButton.SwatchBrush = CreateColorSwatchBrush(summary.TextColor);
                    BoldToggle.IsChecked = ToToggleState(summary.Bold);
                    ItalicToggle.IsChecked = ToToggleState(summary.Italic);
                    UnderlineToggle.IsChecked = ToToggleState(summary.Underline);
                    if (summary.TextAlign.IsMixed)
                    {
                        AlignCombo.PlaceholderText = MixedValuePlaceholder;
                        AlignCombo.SelectedIndex = -1;
                    }
                    else
                    {
                        AlignCombo.PlaceholderText = string.Empty;
                        AlignCombo.SelectedIndex = summary.TextAlign.Value switch
                        {
                            TextAlign.Center => 1,
                            TextAlign.Right => 2,
                            _ => 0,
                        };
                    }

                    SetNumericField(LineSpacingBox, summary.LineSpacing);
                }
            }

            var layerItems = _viewModel.Document.Layers
                .OrderByDescending(l => l.Order)
                .Select(l => new LayerListItem(l.Id, l.Name, l.IsVisible, l.IsLocked, l.Order))
                .ToList();
            if (LayersList.ItemsSource is not IReadOnlyList<LayerListItem> currentLayerItems ||
                !currentLayerItems.SequenceEqual(layerItems))
            {
                LayersList.ItemsSource = layerItems;
            }

            var selectedLayerItem = layerItems.FirstOrDefault(
                l => string.Equals(l.Id, _viewModel.CurrentLayer.Id, StringComparison.Ordinal));
            if (!Equals(LayersList.SelectedItem, selectedLayerItem))
            {
                LayersList.SelectedItem = selectedLayerItem;
            }

            var objectItems = BuildObjectListItems(_viewModel.CurrentLayer.Id);
            if (ObjectsList.ItemsSource is not IReadOnlyList<ObjectListItem> currentObjectItems ||
                !currentObjectItems.SequenceEqual(objectItems))
            {
                ObjectsList.ItemsSource = objectItems;
            }

            ObjectListItem? selectedObjectItem = null;
            if (GroupService.GetSingleGroupId(selection) is { } selectedGroupId)
            {
                selectedObjectItem = objectItems.FirstOrDefault(
                    item => item.IsGroup && string.Equals(item.GroupId, selectedGroupId, StringComparison.Ordinal));
            }
            else if (primary is not null && primary.LayerId == _viewModel.CurrentLayer.Id)
            {
                selectedObjectItem = objectItems.FirstOrDefault(
                    item => !item.IsGroup && string.Equals(item.ObjectId, primary.Id, StringComparison.Ordinal));
            }

            if (!Equals(ObjectsList.SelectedItem, selectedObjectItem))
            {
                ObjectsList.SelectedItem = selectedObjectItem;
            }
            CurrentLayerInfo.Text =
                $"目前圖層：{_viewModel.CurrentLayer.Name}（{_viewModel.CurrentLayerObjectCount} 個物件）" +
                (_viewModel.CurrentLayer.IsVisible ? string.Empty : "（隱藏）") +
                (_viewModel.CurrentLayer.IsLocked ? "（鎖定）" : string.Empty);
            UndoMenuItem.IsEnabled = _viewModel.History.CanUndo;
            RedoMenuItem.IsEnabled = _viewModel.History.CanRedo;
            UndoButton.IsEnabled = _viewModel.History.CanUndo;
            RedoButton.IsEnabled = _viewModel.History.CanRedo;
        }
        finally
        {
            _isApplyingInspector = false;
        }

        if (_isLoaded)
        {
            DispatcherQueue.TryEnqueue(() =>
                InspectorScroll.ChangeView(null, inspectorOffset, null, disableAnimation: true));
        }
    }

    private void UpdateChrome()
    {
        var fileName = string.IsNullOrWhiteSpace(_viewModel.CurrentFilePath)
            ? "未命名"
            : IOPath.GetFileName(_viewModel.CurrentFilePath);
        Title = $"{fileName}{(_viewModel.IsDirty ? " *" : string.Empty)} - 我的向量畫布";
        DirtyText.Text = _viewModel.IsDirty ? "● 未儲存" : string.Empty;
        StatusTextBlock.Text =
            $"{_viewModel.StatusText}　｜　圖層：{_viewModel.CurrentLayer.Name}　｜　{_viewModel.SelectionSummary}";
        CanvasInfoText.Text =
            $"{GetPageDisplayName()}　｜　格線 {(_settings.Current.ShowGrid ? "開" : "關")}　｜　吸附 {(_settings.Current.SnapToGrid ? "開" : "關")}";
        UndoMenuItem.IsEnabled = _viewModel.History.CanUndo;
        RedoMenuItem.IsEnabled = _viewModel.History.CanRedo;
        UndoButton.IsEnabled = _viewModel.History.CanUndo;
        RedoButton.IsEnabled = _viewModel.History.CanRedo;
        CutMenuItem.IsEnabled = _viewModel.HasSelection;
        CopyMenuItem.IsEnabled = _viewModel.HasSelection;
        DuplicateMenuItem.IsEnabled = _viewModel.HasSelection;
        DeleteMenuItem.IsEnabled = _viewModel.HasSelection;
        GroupMenuItem.IsEnabled = _viewModel.CanGroupSelection;
        UngroupMenuItem.IsEnabled = _viewModel.CanUngroupSelection;
    }

    private string GetPageDisplayName()
    {
        var canvas = _viewModel.Document.Canvas;
        return canvas.Preset switch
        {
            "A4-portrait" => "A4 直式",
            "A4-landscape" => "A4 橫式",
            "A3-landscape" => "A3 橫式",
            "Letter-landscape" => "Letter 橫式",
            "16-9" => "16:9",
            _ => $"{canvas.Width:0} × {canvas.Height:0}",
        };
    }

    private SceneObject? PrimarySelection => _viewModel.PrimarySelection;

    private void ShowGridToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector)
        {
            return;
        }

        var showGrid = ShowGridToggle.IsOn;
        if (_settings.Current.ShowGrid == showGrid)
        {
            return;
        }

        _settings.Current.ShowGrid = showGrid;
        _settings.Save();
        UpdateGrid(
            Math.Max(1, _viewModel.Document.Canvas.Width),
            Math.Max(1, _viewModel.Document.Canvas.Height));
        UpdateChrome();
    }

    private void SnapToGridToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector)
        {
            return;
        }

        var snapToGrid = SnapToGridToggle.IsOn;
        if (_settings.Current.SnapToGrid == snapToGrid)
        {
            return;
        }

        _settings.Current.SnapToGrid = snapToGrid;
        _settings.Save();
        UpdateChrome();
    }

    private void AutoSelectToolToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector)
        {
            return;
        }

        var autoSelect = AutoSelectToolToggle.IsOn;
        if (_settings.Current.AutoSelectToolOnObjectClick == autoSelect)
        {
            return;
        }

        _settings.Current.AutoSelectToolOnObjectClick = autoSelect;
        _settings.Save();
        UpdateChrome();
    }

    private void CanvasSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoaded || _isApplyingInspector)
        {
            return;
        }

        if ((CanvasSizeCombo.SelectedItem as ComboBoxItem)?.Tag is not string preset)
        {
            return;
        }

        ApplyPagePreset(preset);
    }

    private void CanvasBackground_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector || sender is not Button { Tag: string id })
        {
            return;
        }

        if (CanvasBackgroundPalette.Get(id) is not { } option)
        {
            return;
        }

        var background = ColorHelper.ToHex(option.Color);
        if (string.Equals(_viewModel.Document.Canvas.Background, background, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _viewModel.PushUndo("canvas-background");
        _viewModel.Document.Canvas.Background = background;
        _viewModel.MarkDirty();
        UpdateCanvasBackgroundSelection();
        _viewModel.SetStatus($"畫布背景已設為{_resourceLoader.GetString(option.NameResourceKey)}");
    }

    // ---------------------------------------------------------------- inspector handlers

    private void Rotate0_Click(object sender, RoutedEventArgs e) => SetRotation(0);

    private void Rotate90_Click(object sender, RoutedEventArgs e) => SetRotation(90);

    private void Rotate180_Click(object sender, RoutedEventArgs e) => SetRotation(180);

    private void Rotate270_Click(object sender, RoutedEventArgs e) => SetRotation(270);

    private void SetRotation(double angle)
    {
        if (!_viewModel.HasSelection)
        {
            return;
        }

        var normalizedTarget = ObjectTransform.NormalizeAngle(angle);
        var brokeJoints = false;
        var brokeExternalOnly = false;
        if (_viewModel.Selection.Count > 1)
        {
            var bounds = _viewModel.GetSelectionBounds();
            var pivot = new PointD(bounds.CenterX, bounds.CenterY);

            if (GroupService.GetSingleGroupId(_viewModel.Selection) is { } groupId)
            {
                var groupInfo = _viewModel.Document.GetOrCreateGroup(groupId);
                var delta = ObjectTransform.NormalizeAngle(normalizedTarget - groupInfo.Rotation);
                if (delta <= 0.0001 || delta >= 359.9999)
                {
                    return;
                }

                _viewModel.PushUndo();
                brokeJoints = BreakExternalSelectionJoints();
                brokeExternalOnly = true;
                foreach (var item in _viewModel.Selection)
                {
                    item.Transform.RotateAround(pivot, delta);
                }

                groupInfo.Rotation = normalizedTarget;
            }
            else if (normalizedTarget > 0.0001)
            {
                _viewModel.PushUndo();
                brokeJoints = BreakExternalSelectionJoints();
                brokeExternalOnly = true;
                foreach (var item in _viewModel.Selection)
                {
                    item.Transform.RotateAround(pivot, normalizedTarget);
                }
            }
            else
            {
                var anyRotated = _viewModel.Selection.Any(
                    item => ObjectTransform.NormalizeAngle(item.Transform.Rotation) is > 0.0001 and < 359.9999);
                if (!anyRotated)
                {
                    return;
                }

                _viewModel.PushUndo();
                foreach (var item in _viewModel.Selection)
                {
                    if (ObjectTransform.NormalizeAngle(item.Transform.Rotation) is > 0.0001 and < 359.9999)
                    {
                        brokeJoints |= BreakPolygonJoints(item);
                        item.Transform.Rotation = 0;
                    }
                }
            }
        }
        else
        {
            var item = _viewModel.Selection[0];
            var delta = ObjectTransform.NormalizeAngle(normalizedTarget - item.Transform.Rotation);
            if (delta <= 0.0001 || delta >= 359.9999)
            {
                return;
            }

            _viewModel.PushUndo();
            brokeJoints |= BreakPolygonJoints(item);
            item.Transform.Rotation = normalizedTarget;
        }

        if (brokeJoints)
        {
            _viewModel.SetStatus(brokeExternalOnly ? "旋轉群組時已解除外部共用點" : "旋轉圖形時已解除共用點");
        }

        _viewModel.MarkDirty();
    }

    private void FlipHorizontal_Click(object sender, RoutedEventArgs e) => FlipSelection(horizontal: true);

    private void FlipVertical_Click(object sender, RoutedEventArgs e) => FlipSelection(horizontal: false);

    private void FlipSelection(bool horizontal)
    {
        if (!_viewModel.HasSelection)
        {
            return;
        }

        _viewModel.PushUndo();
        var brokeJoints = false;
        var brokeExternalOnly = false;
        if (_viewModel.Selection.Count > 1)
        {
            var bounds = _viewModel.GetSelectionBounds();
            brokeJoints = BreakExternalSelectionJoints();
            brokeExternalOnly = true;
            foreach (var item in _viewModel.Selection)
            {
                if (horizontal)
                {
                    item.Transform.FlipHorizontalAround(bounds.CenterX);
                }
                else
                {
                    item.Transform.FlipVerticalAround(bounds.CenterY);
                }
            }

            if (GroupService.GetSingleGroupId(_viewModel.Selection) is { } groupId)
            {
                var groupInfo = _viewModel.Document.GetOrCreateGroup(groupId);
                groupInfo.Rotation = ObjectTransform.NormalizeAngle(-groupInfo.Rotation);
            }
        }
        else
        {
            var item = _viewModel.Selection[0];
            brokeJoints |= BreakPolygonJoints(item);
            if (horizontal)
            {
                item.Transform.FlipHorizontalAround(item.Transform.CenterX);
            }
            else
            {
                item.Transform.FlipVerticalAround(item.Transform.CenterY);
            }
        }

        if (brokeJoints)
        {
            _viewModel.SetStatus(brokeExternalOnly ? "翻轉群組時已解除外部共用點" : "翻轉圖形時已解除共用點");
        }

        _viewModel.MarkDirty();
    }

    private void ActionDuplicate_Click(object sender, RoutedEventArgs e)
    {
        DuplicateSelection();
    }

    private void ActionRotate90_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.HasSelection)
        {
            return;
        }

        _viewModel.PushUndo();
        var brokeJoints = false;
        var brokeExternalOnly = false;
        if (_viewModel.Selection.Count > 1)
        {
            var bounds = _viewModel.GetSelectionBounds();
            var pivot = new PointD(bounds.CenterX, bounds.CenterY);
            brokeJoints = BreakExternalSelectionJoints();
            brokeExternalOnly = true;
            foreach (var item in _viewModel.Selection)
            {
                item.Transform.RotateAround(pivot, 90);
            }

            if (GroupService.GetSingleGroupId(_viewModel.Selection) is { } groupId)
            {
                var groupInfo = _viewModel.Document.GetOrCreateGroup(groupId);
                groupInfo.Rotation = ObjectTransform.NormalizeAngle(groupInfo.Rotation + 90);
            }
        }
        else
        {
            var item = _viewModel.Selection[0];
            brokeJoints |= BreakPolygonJoints(item);
            item.Transform.Rotation = ObjectTransform.NormalizeAngle(item.Transform.Rotation + 90);
        }

        if (brokeJoints)
        {
            _viewModel.SetStatus(brokeExternalOnly ? "旋轉群組時已解除外部共用點" : "旋轉圖形時已解除共用點");
        }

        _viewModel.MarkDirty();
    }

    private void ActionFlipHorizontal_Click(object sender, RoutedEventArgs e)
    {
        FlipHorizontal_Click(sender, e);
    }

    private void ActionFlipVertical_Click(object sender, RoutedEventArgs e)
    {
        FlipVertical_Click(sender, e);
    }

    private void ActionDelete_Click(object sender, RoutedEventArgs e)
    {
        DeleteSelection();
    }

    private void InspectorCollapseButton_Click(object sender, RoutedEventArgs e)
    {
        SetInspectorVisible(false);
    }

    private void InspectorExpandButton_Click(object sender, RoutedEventArgs e)
    {
        SetInspectorVisible(true);
    }

    private void SetInspectorVisible(bool visible)
    {
        InspectorColumn.Width = new GridLength(visible ? 320 : 0);
        InspectorPanelHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        InspectorExpandButton.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        PositionSelectionActions();
        if (!visible)
        {
            FocusSink.Focus(FocusState.Programmatic);
        }
    }

    private void OpacitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        var value = Math.Clamp(e.NewValue, 0, 1);
        if (!SelectionPropertyService.ApplyOpacity(_viewModel.Selection, value, () => _viewModel.PushUndo("opacity")))
        {
            return;
        }

        OpacityValueText.Text = $"{Math.Round(value * 100):0}%";
        _viewModel.MarkDirty();
    }

    private void BringForward_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PushUndo();
        _viewModel.BringForward();
    }

    private void SendBackward_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PushUndo();
        _viewModel.SendBackward();
    }

    private void BringToFront_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PushUndo();
        _viewModel.BringToFront();
    }

    private void SendToBack_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.PushUndo();
        _viewModel.SendToBack();
    }

    private void AlignLeft_Click(object sender, RoutedEventArgs e) => Align(AlignKind.Left);

    private void AlignCenterX_Click(object sender, RoutedEventArgs e) => Align(AlignKind.CenterX);

    private void AlignRight_Click(object sender, RoutedEventArgs e) => Align(AlignKind.Right);

    private void AlignTop_Click(object sender, RoutedEventArgs e) => Align(AlignKind.Top);

    private void AlignCenterY_Click(object sender, RoutedEventArgs e) => Align(AlignKind.CenterY);

    private void AlignBottom_Click(object sender, RoutedEventArgs e) => Align(AlignKind.Bottom);

    private void Align(AlignKind kind)
    {
        if (!_viewModel.HasSelection)
        {
            return;
        }

        _viewModel.PushUndo();
        _viewModel.AlignSelection(kind);
    }

    private ShapeToolStyle GetShapeStyle(ShapeKind kind)
    {
        var key = kind.ToString();
        if (!_settings.Current.ShapeToolStyles.TryGetValue(key, out var style) || style is null)
        {
            style = new ShapeToolStyle();
            _settings.Current.ShapeToolStyles[key] = style;
        }

        return style;
    }

    private void SaveShapeStyle(ShapeObject shape)
    {
        var style = GetShapeStyle(shape.Kind);
        style.Fill = shape.Fill;
        style.Stroke = shape.Stroke;
        style.StrokeWidth = shape.StrokeWidth;
        style.Dash = shape.Dash;
        style.CornerRadius = shape.CornerRadius;
        style.IsFilled = shape.IsFilled;
        style.IsStroked = shape.IsStroked;
    }

    private void ApplyTextStyle(TextObject text)
    {
        var style = _settings.Current.TextStyle;
        text.FontFamily = style.FontFamily;
        text.FontSize = Math.Clamp(style.FontSize, TextObject.MinFontSize, TextObject.MaxFontSize);
        text.FontWeight = style.FontWeight;
        text.Bold = style.Bold;
        text.Italic = style.Italic;
        text.Underline = style.Underline;
        text.Color = style.Color;
        text.Align = style.Align;
        text.LineSpacing = Math.Clamp(style.LineSpacing, 0.8, 3);
    }

    private void SaveTextStyle(TextObject text)
    {
        var style = _settings.Current.TextStyle;
        style.FontFamily = text.FontFamily;
        style.FontSize = text.FontSize;
        style.FontWeight = text.FontWeight;
        style.Bold = text.Bold;
        style.Italic = text.Italic;
        style.Underline = text.Underline;
        style.Color = text.Color;
        style.Align = text.Align;
        style.LineSpacing = text.LineSpacing;
    }

    private void SaveSelectionShapeStyles()
    {
        foreach (var item in _viewModel.Selection)
        {
            switch (item)
            {
                case ShapeObject shape:
                    SaveShapeStyle(shape);
                    break;
                case PolygonObject polygon:
                    SavePolygonStyle(polygon);
                    break;
                case PathObject path:
                    _pencilStroke = path.Stroke;
                    _pencilStrokeWidth = path.StrokeWidth;
                    _pencilDash = path.Dash;
                    break;
            }
        }
    }

    private void SaveSelectionTextStyles()
    {
        if (_viewModel.Selection.OfType<TextObject>().FirstOrDefault() is { } firstText)
        {
            SaveTextStyle(firstText);
        }
    }

    private string GetFallbackFill(SceneObject obj) => obj switch
    {
        ShapeObject shape => GetShapeStyle(shape.Kind).Fill,
        PolygonObject => GetPolygonStyle().Fill,
        _ => "#FF4F9CFF",
    };

    private string GetFallbackStroke(SceneObject obj) => obj switch
    {
        ShapeObject shape => GetShapeStyle(shape.Kind).Stroke,
        PolygonObject => GetPolygonStyle().Stroke,
        _ => "#FF1F2937",
    };

    private bool CanHandleColorChange() =>
        !_isApplyingInspector && DateTime.UtcNow >= _colorGuardUntil && _viewModel.HasSelection;

    private void FillColorButton_ColorChanged(object? sender, Color color)
    {
        if (!CanHandleColorChange())
        {
            return;
        }

        var fill = ColorHelper.ToHex(color);
        if (!SelectionPropertyService.ApplyFillColor(_viewModel.Selection, fill, color.A > 0, () => _viewModel.PushUndo("fill")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        FillColorButton.SwatchBrush = ColorHelper.Brush(fill);
        _viewModel.MarkDirty();
    }

    private void FillEnabledToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        var enabled = FillEnabledToggle.IsChecked == true;
        if (!SelectionPropertyService.ApplyFillEnabled(_viewModel.Selection, enabled, GetFallbackFill, () => _viewModel.PushUndo("fill")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        _viewModel.MarkDirty();
    }

    private void StrokeEnabledToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        var enabled = StrokeEnabledToggle.IsChecked == true;
        if (!SelectionPropertyService.ApplyStrokeEnabled(_viewModel.Selection, enabled, GetFallbackStroke, () => _viewModel.PushUndo("stroke")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        _viewModel.MarkDirty();
    }

    private void StrokeColorButton_ColorChanged(object? sender, Color color)
    {
        if (!CanHandleColorChange())
        {
            return;
        }

        var stroke = ColorHelper.ToHex(color);
        if (!SelectionPropertyService.ApplyStrokeColor(_viewModel.Selection, stroke, color.A > 0, () => _viewModel.PushUndo("stroke")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        StrokeColorButton.SwatchBrush = ColorHelper.Brush(stroke);
        _viewModel.MarkDirty();
    }

    private void StrokeWidthBox_ValueChanged(object? sender, NumericFieldValueChangedEventArgs args)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection || double.IsNaN(args.Value))
        {
            return;
        }

        if (!SelectionPropertyService.ApplyStrokeWidth(_viewModel.Selection, args.Value, () => _viewModel.PushUndo("strokeWidth")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        _viewModel.MarkDirty();
    }

    private void CornerRadiusBox_ValueChanged(object? sender, NumericFieldValueChangedEventArgs args)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection || double.IsNaN(args.Value))
        {
            return;
        }

        if (!SelectionPropertyService.ApplyCornerRadius(_viewModel.Selection, args.Value, () => _viewModel.PushUndo("cornerRadius")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        _viewModel.MarkDirty();
    }

    private void DashCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingInspector || DateTime.UtcNow < _colorGuardUntil || !_viewModel.HasSelection)
        {
            return;
        }

        if (DashCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var value = item.Tag as string ?? "solid";
        if (!SelectionPropertyService.ApplyDash(_viewModel.Selection, value, () => _viewModel.PushUndo()))
        {
            return;
        }

        SaveSelectionShapeStyles();
        _viewModel.MarkDirty();
    }

    private void PencilColorButton_ColorChanged(object? sender, Color color)
    {
        if (!CanHandleColorChange())
        {
            return;
        }

        var stroke = ColorHelper.ToHex(color);
        if (!SelectionPropertyService.ApplyStrokeColor(_viewModel.Selection, stroke, color.A > 0, () => _viewModel.PushUndo("pencilStroke")))
        {
            return;
        }

        _pencilStroke = stroke;
        PencilColorButton.SwatchBrush = ColorHelper.Brush(stroke);
        _viewModel.MarkDirty();
    }

    private void PencilWidthBox_ValueChanged(object? sender, NumericFieldValueChangedEventArgs args)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection || double.IsNaN(args.Value))
        {
            return;
        }

        if (!SelectionPropertyService.ApplyStrokeWidth(_viewModel.Selection, args.Value, () => _viewModel.PushUndo("pencilWidth")))
        {
            return;
        }

        _pencilStrokeWidth = Math.Clamp(args.Value, 1, 50);
        _viewModel.MarkDirty();
    }

    private void PencilDashCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        if (PencilDashCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var value = item.Tag as string ?? "solid";
        if (!SelectionPropertyService.ApplyDash(_viewModel.Selection, value, () => _viewModel.PushUndo()))
        {
            return;
        }

        _pencilDash = value;
        _viewModel.MarkDirty();
    }

    private void FontFamilyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection || FontFamilyCombo.SelectedItem is not FontOption font)
        {
            return;
        }

        if (!SelectionPropertyService.ApplyFontFamily(_viewModel.Selection, font.FamilyName, () => _viewModel.PushUndo()))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void FontSizeBox_ValueChanged(object? sender, NumericFieldValueChangedEventArgs args)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection || double.IsNaN(args.Value))
        {
            return;
        }

        if (!SelectionPropertyService.ApplyFontSize(_viewModel.Selection, args.Value, () => _viewModel.PushUndo("fontSize")))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void TextColorButton_ColorChanged(object? sender, Color color)
    {
        if (!CanHandleColorChange())
        {
            return;
        }

        var value = ColorHelper.ToHex(color);
        if (!SelectionPropertyService.ApplyTextColor(_viewModel.Selection, value, () => _viewModel.PushUndo("textColor")))
        {
            return;
        }

        TextColorButton.SwatchBrush = ColorHelper.Brush(value);
        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void FontWeightCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        if (FontWeightCombo.SelectedItem is not ComboBoxItem { Tag: string tag } ||
            !int.TryParse(tag, out var weight))
        {
            return;
        }

        if (!SelectionPropertyService.ApplyFontWeight(_viewModel.Selection, weight, () => _viewModel.PushUndo("fontWeight")))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void BoldToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        var bold = BoldToggle.IsChecked == true;
        var weight = bold ? 700 : 400;
        if (!SelectionPropertyService.ApplyFontWeight(_viewModel.Selection, weight, () => _viewModel.PushUndo("fontWeight")))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void ItalicToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        var italic = ItalicToggle.IsChecked == true;
        if (!SelectionPropertyService.ApplyItalic(_viewModel.Selection, italic, () => _viewModel.PushUndo()))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void UnderlineToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        var underline = UnderlineToggle.IsChecked == true;
        if (!SelectionPropertyService.ApplyUnderline(_viewModel.Selection, underline, () => _viewModel.PushUndo()))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void AlignCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection)
        {
            return;
        }

        if (AlignCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        var value = item.Tag as string ?? "Left";
        var align = value switch
        {
            "Center" => TextAlign.Center,
            "Right" => TextAlign.Right,
            _ => TextAlign.Left,
        };
        if (!SelectionPropertyService.ApplyTextAlign(_viewModel.Selection, align, () => _viewModel.PushUndo()))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private void LineSpacingBox_ValueChanged(object? sender, NumericFieldValueChangedEventArgs args)
    {
        if (_isApplyingInspector || !_viewModel.HasSelection || double.IsNaN(args.Value))
        {
            return;
        }

        if (!SelectionPropertyService.ApplyLineSpacing(_viewModel.Selection, args.Value, () => _viewModel.PushUndo("lineSpacing")))
        {
            return;
        }

        SaveSelectionTextStyles();
        _viewModel.MarkDirty();
    }

    private async void ReplaceImage_Click(object sender, RoutedEventArgs e)
    {
        if (PrimarySelection is not ImageObject image || _isPickingImage)
        {
            return;
        }

        _isPickingImage = true;
        try
        {
            Activate();
            var path = await PickImageFilePathAsync();
            if (path is null)
            {
                return;
            }

            var bytes = await File.ReadAllBytesAsync(path);
            var info = await _assets.AddAsync(bytes, IOPath.GetExtension(path), IOPath.GetFileName(path));
            _viewModel.PushUndo();
            _viewModel.Document.AddAsset(info);
            image.AssetId = info.Id;
            _viewModel.MarkDirty();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Replace image failed");
            await ShowMessageAsync("替換圖片失敗", exception.Message);
        }
        finally
        {
            _isPickingImage = false;
        }
    }

}

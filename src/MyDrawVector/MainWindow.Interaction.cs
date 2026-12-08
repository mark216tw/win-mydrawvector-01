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
    // ---------------------------------------------------------------- pointer input

    private void CanvasHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        FocusSink.Focus(FocusState.Programmatic);
        var screenPoint = e.GetCurrentPoint(CanvasHost).Position;
        var worldPoint = ScreenToWorld(screenPoint);
        var properties = e.GetCurrentPoint(CanvasHost).Properties;
        var isCtrl = IsKeyDown(VirtualKey.Control);
        var isShift = IsKeyDown(VirtualKey.Shift);

        if (_isDrawingPolygon)
        {
            if (properties.IsRightButtonPressed)
            {
                UndoLastDraftPolygonVertex();
                e.Handled = true;
                return;
            }

            if (properties.IsLeftButtonPressed && !IsKeyDown(VirtualKey.Space))
            {
                HandlePolygonDraftClick(screenPoint, worldPoint, isShift);
                e.Handled = true;
                return;
            }
        }

        if (_editingPolygon is not null)
        {
            if (properties.IsRightButtonPressed && HandlePolygonEditRightClick(screenPoint))
            {
                e.Handled = true;
                return;
            }

            if (properties.IsLeftButtonPressed && !IsKeyDown(VirtualKey.Space))
            {
                if (HandlePolygonEditPointerPressed(screenPoint, e.Pointer))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        if (properties.IsMiddleButtonPressed ||
            properties.IsRightButtonPressed ||
            _tool == EditorTool.Pan ||
            IsKeyDown(VirtualKey.Space))
        {
            BeginPan(screenPoint);
            CanvasHost.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }

        if (!properties.IsLeftButtonPressed)
        {
            return;
        }

        if (IsPolygonTool(_tool))
        {
            HandlePolygonDraftClick(screenPoint, worldPoint, isShift);
            e.Handled = true;
            return;
        }

        if (_viewModel.Selection.Count == 1)
        {
            var handle = HitTestHandle(_viewModel.Selection[0], screenPoint);
            if (handle >= 0)
            {
                BeginTransformGesture(handle, screenPoint, worldPoint);
                CanvasHost.CapturePointer(e.Pointer);
                e.Handled = true;
                return;
            }
        }
        else if (_viewModel.Selection.Count > 1)
        {
            var groupHandle = HitTestGroupHandle(_viewModel.GetSelectionBounds(), screenPoint);
            if (groupHandle >= 0)
            {
                BeginGroupTransformGesture(groupHandle, screenPoint, worldPoint);
                CanvasHost.CapturePointer(e.Pointer);
                e.Handled = true;
                return;
            }
        }

        var hit = HitTestObject(worldPoint);
        if (hit is not null)
        {
            if (hit.LayerId is not null && _viewModel.Document.FindLayer(hit.LayerId) is { } hitLayer)
            {
                _viewModel.SetCurrentLayer(hitLayer);
            }

            if (_settings.Current.AutoSelectToolOnObjectClick && _tool != EditorTool.Select)
            {
                SetTool(EditorTool.Select);
            }

            if (isCtrl || isShift)
            {
                _viewModel.Select(hit, additive: true);
                e.Handled = true;
                return;
            }

            if (_viewModel.Selection.Count > 1 && _viewModel.Selection.Contains(hit))
            {
                BeginMoveGesture(screenPoint, worldPoint);
                CanvasHost.CapturePointer(e.Pointer);
                e.Handled = true;
                return;
            }

            if (hit is PolygonObject polygon && polygon.OutermostGroupId is null && _tool == EditorTool.Select)
            {
                EnterPolygonEditMode(polygon);
                if (ReferenceEquals(_editingPolygon, polygon))
                {
                    BeginMoveGesture(screenPoint, worldPoint);
                    CanvasHost.CapturePointer(e.Pointer);
                    e.Handled = true;
                    return;
                }
            }

            if (!_viewModel.Selection.Contains(hit))
            {
                _viewModel.Select(hit, additive: false);
            }

            BeginMoveGesture(screenPoint, worldPoint);
            CanvasHost.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }

        if (_tool == EditorTool.Select &&
            !isCtrl &&
            !isShift &&
            _viewModel.Selection.Count > 1 &&
            _viewModel.GetSelectionBounds().Contains(worldPoint.X, worldPoint.Y))
        {
            BeginMoveGesture(screenPoint, worldPoint);
            CanvasHost.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }

        switch (_tool)
        {
            case EditorTool.Select:
                BeginMarquee(screenPoint, isCtrl || isShift);
                CanvasHost.CapturePointer(e.Pointer);
                e.Handled = true;
                break;
            case EditorTool.Text:
                if (CanCreateOnCurrentLayer())
                {
                    _ = AddTextAtAsync(worldPoint);
                }

                e.Handled = true;
                break;
            case EditorTool.Pencil:
                if (CanCreateOnCurrentLayer())
                {
                    BeginPencil(screenPoint, worldPoint);
                    CanvasHost.CapturePointer(e.Pointer);
                }

                e.Handled = true;
                break;
            case EditorTool.Rectangle:
            case EditorTool.RoundedRectangle:
            case EditorTool.Ellipse:
            case EditorTool.Line:
            case EditorTool.Arrow:
            case EditorTool.Triangle:
            case EditorTool.Diamond:
            case EditorTool.Pentagon:
            case EditorTool.Hexagon:
            case EditorTool.Star:
            case EditorTool.SpeechBubble:
                if (CanCreateOnCurrentLayer())
                {
                    BeginShape(screenPoint, worldPoint);
                    CanvasHost.CapturePointer(e.Pointer);
                }

                e.Handled = true;
                break;
        }
    }

    private void BeginPan(Point screenPoint)
    {
        HideSelectionActions();
        _dragMode = DragMode.Pan;
        _isPanning = true;
        _panStart = screenPoint;
        _panOrigin = _pan;
        CanvasHost.SetCursor(InputSystemCursorShape.SizeAll);
    }

    private bool CanCreateOnCurrentLayer()
    {
        var layer = _viewModel.CurrentLayer;
        if (layer.IsLocked)
        {
            _viewModel.SetStatus("目前圖層已鎖定，請先解鎖");
            return false;
        }

        if (!layer.IsVisible)
        {
            _viewModel.SetStatus("目前圖層已隱藏，請先顯示");
            return false;
        }

        return true;
    }

    private void UpdateCursor()
    {
        if (_tool == EditorTool.Pan)
        {
            CanvasHost.SetCursor(InputSystemCursorShape.SizeAll);
        }
        else if (IsPolygonTool(_tool))
        {
            CanvasHost.SetCursor(InputSystemCursorShape.Cross);
        }
        else
        {
            CanvasHost.SetCursor(InputSystemCursorShape.Arrow);
        }
    }

    private void CanvasHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var screenPoint = e.GetCurrentPoint(CanvasHost).Position;
        var worldPoint = ScreenToWorld(screenPoint);

        if (_isDrawingPolygon && _dragMode == DragMode.None)
        {
            UpdatePolygonDraftCursor(screenPoint, worldPoint);
            return;
        }

        if (_editingPolygon is not null && _dragMode == DragMode.None)
        {
            UpdatePolygonEditHover(screenPoint);
            return;
        }

        switch (_dragMode)
        {
            case DragMode.Pan:
                if (_isPanning)
                {
                    _pan = _panOrigin + new Vector2(
                        (float)(screenPoint.X - _panStart.X),
                        (float)(screenPoint.Y - _panStart.Y));
                    ApplyView();
                }

                break;
            case DragMode.Move:
                if (!TryArmDragGesture(screenPoint))
                {
                    break;
                }

                MoveSelection(worldPoint);
                break;
            case DragMode.Resize:
                if (!TryArmDragGesture(screenPoint))
                {
                    break;
                }

                var lockAspect = _isGroupTransform
                    ? IsKeyDown(VirtualKey.Shift)
                    : _dragObject is ImageObject
                        ? !IsKeyDown(VirtualKey.Shift)
                        : IsKeyDown(VirtualKey.Shift);
                ResizeSelection(worldPoint, lockAspect);
                break;
            case DragMode.Rotate:
                if (!TryArmDragGesture(screenPoint))
                {
                    break;
                }

                RotateSelection(worldPoint, IsKeyDown(VirtualKey.Shift));
                break;
            case DragMode.Marquee:
                UpdateMarquee(screenPoint);
                break;
            case DragMode.Shape:
                UpdateShapePreview(screenPoint);
                break;
            case DragMode.Pencil:
                AppendPencilPoint(screenPoint, worldPoint);
                break;
            case DragMode.PolygonVertex:
                DragPolygonVertex(worldPoint);
                break;
        }
    }

    private void CanvasHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var screenPoint = e.GetCurrentPoint(CanvasHost).Position;
        var worldPoint = ScreenToWorld(screenPoint);

        switch (_dragMode)
        {
            case DragMode.Move:
            case DragMode.Resize:
            case DragMode.Rotate:
                FinishTransformGesture();
                break;
            case DragMode.Marquee:
                FinishMarquee(screenPoint);
                break;
            case DragMode.Shape:
                FinishShape(worldPoint);
                break;
            case DragMode.Pencil:
                FinishPencil();
                break;
            case DragMode.PolygonVertex:
                FinishPolygonVertexDrag();
                break;
        }

        _dragMode = DragMode.None;
        _isPanning = false;
        CanvasHost.ReleasePointerCapture(e.Pointer);
        PreviewCanvas.Children.Clear();
        RenderOverlay();
        UpdateCursor();
    }

    private void CanvasHost_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        CancelInteraction();
        CanvasHost.ReleasePointerCapture(e.Pointer);
        UpdateCursor();
    }

    private void CanvasHost_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_dragMode == DragMode.None)
        {
            return;
        }

        CancelInteraction();
        UpdateCursor();
    }

    private void CancelInteraction()
    {
        if (_gestureBeforeJson is not null)
        {
            _viewModel.SetDocument(
                Core.Serialization.DocumentSerializer.Deserialize(_gestureBeforeJson),
                _viewModel.CurrentFilePath,
                resetHistory: false);
        }

        _dragMode = DragMode.None;
        _isPanning = false;
        _gestureBeforeJson = null;
        _gestureChanged = false;
        _dragStartStates.Clear();
        _dragObject = null;
        _isGroupTransform = false;
        _groupStartBounds = default;
        _groupScaleSession = null;
        _resizeHandle = -1;
        _jointTranslationSession = null;
        _jointsBrokenForTransform = false;
        _moveSnapSession = null;
        _moveEdgeSnapPreview = null;
        _moveGestureArmed = false;
        _hoveredHandleIndex = -1;
        PreviewCanvas.Children.Clear();
        RenderAll();
    }

    private void CanvasHost_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(CanvasHost);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        var screenPoint = point.Position;
        var worldBefore = ScreenToWorld(screenPoint);
        var factor = delta > 0 ? 1.12 : 1 / 1.12;
        _zoom = Math.Clamp(_zoom * factor, 0.1, 8.0);
        var screenAfter = WorldToScreen(worldBefore);
        _pan += new Vector2(
            (float)(screenPoint.X - screenAfter.X),
            (float)(screenPoint.Y - screenAfter.Y));

        ApplyView();
        e.Handled = true;
    }

    private void CanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_hasFitted && CanvasHost.ActualWidth > 20 && CanvasHost.ActualHeight > 20)
        {
            FitToPage();
        }
        else
        {
            ApplyView();
        }
    }

    private void CanvasHost_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var screenPoint = e.GetPosition(CanvasHost);
        if (_isDrawingPolygon)
        {
            FinishPolygonDraft();
            e.Handled = true;
            return;
        }

        if (_editingPolygon is not null)
        {
            if (_suppressNextPolygonDoubleTap)
            {
                _suppressNextPolygonDoubleTap = false;
                e.Handled = true;
                return;
            }

            var vertexIndex = HitTestPolygonVertex(_editingPolygon, screenPoint);
            if (vertexIndex >= 0)
            {
                TogglePolygonVertexSmooth(_editingPolygon, vertexIndex);
                e.Handled = true;
                return;
            }
        }

        var world = ScreenToWorld(screenPoint);
        var hit = HitTestObject(world);
        if (hit is TextObject text)
        {
            if (_viewModel.Document.FindLayer(text.LayerId) is { } layer)
            {
                _viewModel.SetCurrentLayer(layer);
            }

            SetTool(EditorTool.Select);
            _viewModel.Select(text, additive: false);
            _ = EditTextAsync(text);
            e.Handled = true;
            return;
        }

        if (hit is PolygonObject polygon && polygon.OutermostGroupId is null)
        {
            if (_viewModel.Document.FindLayer(polygon.LayerId) is { } layer)
            {
                _viewModel.SetCurrentLayer(layer);
            }

            EnterPolygonEditMode(polygon);
            e.Handled = true;
        }
    }

    private void CanvasHost_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "放開以插入圖片或開啟檔案";
        e.DragUIOverride.IsCaptionVisible = true;
    }

    private async void CanvasHost_Drop(object sender, DragEventArgs e)
    {
        try
        {
            var world = ScreenToWorld(e.GetPosition(CanvasHost));
            var items = await e.DataView.GetStorageItemsAsync();
            foreach (var item in items.OfType<StorageFile>())
            {
                if (FileAssociationService.IsSupportedFile(item.Path))
                {
                    await OpenPathAsync(item.Path, confirm: true);
                    return;
                }

                if (IsImageExtension(item.FileType))
                {
                    if (!CanCreateOnCurrentLayer())
                    {
                        return;
                    }

                    var bytes = await ReadStorageFileBytesAsync(item);
                    await AddImageObjectAsync(bytes, item.FileType, world);
                }
            }
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Drop failed");
            await ShowMessageAsync("無法插入", exception.Message);
        }
    }

    // ---------------------------------------------------------------- gestures

    private void BeginTransformGesture(int handle, Point screenPoint, PointD worldPoint)
    {
        HideSelectionActions();
        _hoveredHandleIndex = -1;
        var item = _viewModel.Selection[0];
        _dragMode = handle == 8 ? DragMode.Rotate : DragMode.Resize;
        _resizeHandle = handle;
        _dragObject = item;
        _dragStartScreen = screenPoint;
        _dragStartWorld = worldPoint;
        _dragStartStates = [(item, item.Transform.Clone())];
        _gestureBeforeJson = Core.Serialization.DocumentSerializer.SerializeCompact(_viewModel.Document);
        _gestureChanged = false;
        _jointsBrokenForTransform = false;
        _jointTranslationSession = null;
        _moveGestureArmed = false;
        _startRotation = item.Transform.Rotation;
        _startAngle = AngleFromCenter(item.Transform, worldPoint);
        if (IsLineShape(item))
        {
            var startEndpoint = item.Transform.LocalToWorld(new PointD(0, 0));
            var endEndpoint = item.Transform.LocalToWorld(new PointD(item.Transform.Width, item.Transform.Height));
            _lineDragFixedEndpoint = handle == 0 ? endEndpoint : startEndpoint;
        }
    }

    private void BeginGroupTransformGesture(int handle, Point screenPoint, PointD worldPoint)
    {
        HideSelectionActions();
        _hoveredHandleIndex = -1;
        _groupStartBounds = _viewModel.GetSelectionBounds();
        _dragMode = handle == 8 ? DragMode.Rotate : DragMode.Resize;
        _isGroupTransform = true;
        _resizeHandle = handle;
        _dragObject = null;
        _dragStartScreen = screenPoint;
        _dragStartWorld = worldPoint;
        _dragStartStates = _viewModel.Selection
            .Select(item => (item, item.Transform.Clone()))
            .ToList();
        _groupScaleSession = handle == 8 ? null : GroupScaleSession.Create(_viewModel.Selection);
        _gestureBeforeJson = Core.Serialization.DocumentSerializer.SerializeCompact(_viewModel.Document);
        _gestureChanged = false;
        _jointsBrokenForTransform = false;
        _jointTranslationSession = null;
        _moveSnapSession = null;
        _moveEdgeSnapPreview = null;
        _moveGestureArmed = false;
        _startAngle = Math.Atan2(
            worldPoint.Y - _groupStartBounds.CenterY,
            worldPoint.X - _groupStartBounds.CenterX);
        var singleGroupId = GroupService.GetSingleGroupId(_viewModel.Selection);
        _groupStartRotation = singleGroupId is not null
            ? _viewModel.Document.FindGroup(singleGroupId)?.Rotation ?? 0
            : 0;
    }

    private void BreakJointsForTransformIfNeeded()
    {
        if (_jointsBrokenForTransform || _dragObject is not PolygonObject polygon)
        {
            return;
        }

        _jointsBrokenForTransform = true;
        if (VertexJointService.BreakJoints(polygon))
        {
            _gestureChanged = true;
            _viewModel.SetStatus("縮放或旋轉圖形時已解除共用點");
        }
    }

    private void BreakJointsForGroupTransformIfNeeded()
    {
        if (_jointsBrokenForTransform)
        {
            return;
        }

        _jointsBrokenForTransform = true;
        var selectedPolygons = _viewModel.Selection.OfType<PolygonObject>().ToList();
        if (VertexJointService.BreakExternalJoints(_viewModel.Document, selectedPolygons))
        {
            _gestureChanged = true;
            _viewModel.SetStatus("縮放或旋轉群組時已解除外部共用點");
        }
    }

    private bool TryArmDragGesture(Point screenPoint)
    {
        if (_moveGestureArmed)
        {
            return true;
        }

        var ddx = screenPoint.X - _dragStartScreen.X;
        var ddy = screenPoint.Y - _dragStartScreen.Y;
        if ((ddx * ddx) + (ddy * ddy) < MoveDragThreshold * MoveDragThreshold)
        {
            return false;
        }

        _moveGestureArmed = true;
        return true;
    }

    private static bool BreakPolygonJoints(SceneObject item)
    {
        return item is PolygonObject polygon && VertexJointService.BreakJoints(polygon);
    }

    private bool BreakExternalSelectionJoints()
    {
        var selectedPolygons = _viewModel.Selection.OfType<PolygonObject>().ToList();
        return VertexJointService.BreakExternalJoints(_viewModel.Document, selectedPolygons);
    }

    private void BreakJointsForMoveIfNeeded()
    {
        if (_jointTranslationSession is null)
        {
            return;
        }

        _jointTranslationSession = null;
        var brokeJoints = false;
        foreach (var (item, _) in _dragStartStates)
        {
            brokeJoints |= BreakPolygonJoints(item);
        }

        if (brokeJoints)
        {
            _gestureChanged = true;
            _viewModel.SetStatus("移動時按住 Alt 已解除共用點");
        }
    }

    private void BeginMoveGesture(Point screenPoint, PointD worldPoint)
    {
        HideSelectionActions();
        _dragMode = DragMode.Move;
        _dragStartScreen = screenPoint;
        _dragStartWorld = worldPoint;
        _dragStartStates = _viewModel.Selection
            .Select(item => (item, item.Transform.Clone()))
            .ToList();
        _groupScaleSession = null;
        var movedPolygons = _viewModel.Selection.OfType<PolygonObject>().ToList();
        _jointTranslationSession = JointTranslationSession.Create(
            _viewModel.Document,
            movedPolygons);
        _moveSnapSession = null;
        _moveEdgeSnapPreview = null;
        _moveGestureArmed = false;
        if (movedPolygons.Count > 0)
        {
            var excluded = new HashSet<PolygonObject>();
            if (_jointTranslationSession is not null)
            {
                foreach (var partner in _jointTranslationSession.AffectedPolygons)
                {
                    excluded.Add(partner);
                }
            }

            _moveSnapSession = MoveSnapSession.Create(
                _viewModel.Document,
                movedPolygons,
                excluded);
        }

        _gestureBeforeJson = Core.Serialization.DocumentSerializer.SerializeCompact(_viewModel.Document);
        _gestureChanged = false;
    }

    private bool IsSnappingEnabled =>
        _settings.Current.SnapToGrid && !IsKeyDown(VirtualKey.Menu);

    private void MoveSelection(PointD worldPoint)
    {
        var dx = worldPoint.X - _dragStartWorld.X;
        var dy = worldPoint.Y - _dragStartWorld.Y;
        _moveEdgeSnapPreview = null;
        var altHeld = IsKeyDown(VirtualKey.Menu);
        if (altHeld)
        {
            BreakJointsForMoveIfNeeded();
        }

        var snapped = false;
        if (_moveSnapSession is not null && !altHeld)
        {
            snapped = _moveSnapSession.TrySnap(
                dx,
                dy,
                PolygonEdgeSnapRadius / Math.Max(0.0001, _zoom),
                out var snappedPoint,
                out var offset);
            if (snapped)
            {
                dx += offset.X;
                dy += offset.Y;
                _moveEdgeSnapPreview = snappedPoint;
            }
        }

        if (!snapped && IsSnappingEnabled && _dragStartStates.Count > 0)
        {
            var anchor = _dragStartStates[0].Transform;
            dx = GridSnap.Snap(anchor.CenterX + dx, GridSize, SnapThreshold) - anchor.CenterX;
            dy = GridSnap.Snap(anchor.CenterY + dy, GridSize, SnapThreshold) - anchor.CenterY;
        }

        foreach (var (item, start) in _dragStartStates)
        {
            item.Transform.CenterX = start.CenterX + dx;
            item.Transform.CenterY = start.CenterY + dy;
            if (_visuals.TryGetValue(item.Id, out var visual))
            {
                UpdateVisualTransform(visual, item);
            }
        }

        if (_jointTranslationSession is not null)
        {
            foreach (var partner in _jointTranslationSession.Apply(dx, dy))
            {
                if (_visuals.TryGetValue(partner.Id, out var visual))
                {
                    UpdateVisual(visual, partner);
                }
            }
        }

        _gestureChanged = true;
        RenderOverlay();
    }

    private void ResizeSelection(PointD worldPoint, bool lockAspect)
    {
        if (_isGroupTransform)
        {
            ResizeGroup(worldPoint, lockAspect);
            return;
        }

        if (_dragObject is null || _dragStartStates.Count == 0)
        {
            return;
        }

        if (IsLineShape(_dragObject))
        {
            ResizeLineEndpoint(worldPoint, lockAspect);
            return;
        }

        BreakJointsForTransformIfNeeded();

        var start = _dragStartStates[0].Transform;
        var matrix = start.ToMatrix();
        if (!Matrix3x2.Invert(matrix, out var inverse))
        {
            return;
        }

        var local = Vector2.Transform(new Vector2((float)worldPoint.X, (float)worldPoint.Y), inverse);
        var newWidth = start.Width;
        var newHeight = start.Height;
        var handle = _resizeHandle;
        var changesX = handle is 0 or 2 or 3 or 4 or 6 or 7;
        var changesY = handle is 0 or 1 or 2 or 4 or 5 or 6;

        if (handle is 0 or 6 or 7)
        {
            newWidth = start.Width - local.X;
        }
        else if (handle is 2 or 3 or 4)
        {
            newWidth = local.X;
        }

        if (handle is 0 or 1 or 2)
        {
            newHeight = start.Height - local.Y;
        }
        else if (handle is 4 or 5 or 6)
        {
            newHeight = local.Y;
        }

        if (lockAspect)
        {
            var scaleX = start.Width > 0 ? newWidth / start.Width : 1;
            var scaleY = start.Height > 0 ? newHeight / start.Height : 1;
            var scale = changesX && changesY
                ? Math.Max(scaleX, scaleY)
                : changesX
                    ? scaleX
                    : scaleY;
            scale = Math.Max(scale, MinObjectSize / Math.Max(1, Math.Min(start.Width, start.Height)));
            newWidth = start.Width * scale;
            newHeight = start.Height * scale;
        }

        if (!changesX)
        {
            newWidth = start.Width;
        }

        if (!changesY)
        {
            newHeight = start.Height;
        }

        if (IsSnappingEnabled)
        {
            newWidth = GridSnap.Snap(newWidth, GridSize, SnapThreshold);
            newHeight = GridSnap.Snap(newHeight, GridSize, SnapThreshold);
        }

        newWidth = Math.Max(MinObjectSize, newWidth);
        newHeight = Math.Max(MinObjectSize, newHeight);

        var deltaX = 0.0;
        var deltaY = 0.0;
        if (handle is 0 or 6 or 7)
        {
            deltaX = (start.Width - newWidth) / 2;
        }
        else if (handle is 2 or 3 or 4)
        {
            deltaX = -(start.Width - newWidth) / 2;
        }

        if (handle is 0 or 1 or 2)
        {
            deltaY = (start.Height - newHeight) / 2;
        }
        else if (handle is 4 or 5 or 6)
        {
            deltaY = -(start.Height - newHeight) / 2;
        }

        var ex = Vector2.TransformNormal(new Vector2(1, 0), matrix);
        var ey = Vector2.TransformNormal(new Vector2(0, 1), matrix);
        var centerDelta = (ex * (float)deltaX) + (ey * (float)deltaY);

        var target = _dragObject.Transform;
        target.Width = newWidth;
        target.Height = newHeight;
        target.CenterX = start.CenterX + centerDelta.X;
        target.CenterY = start.CenterY + centerDelta.Y;

        if (_dragObject is TextObject text)
        {
            text.FontSize = ExportTextLayout.FitFontSize(text, newWidth, newHeight);
        }

        if (_visuals.TryGetValue(_dragObject.Id, out var visual))
        {
            UpdateVisual(visual, _dragObject);
        }

        _gestureChanged = true;
        RenderOverlay();
    }

    private void ResizeLineEndpoint(PointD worldPoint, bool constrainAngle)
    {
        if (_dragObject is null)
        {
            return;
        }

        var fixedPoint = _lineDragFixedEndpoint;
        var movingPoint = worldPoint;
        if (constrainAngle)
        {
            movingPoint = SnapLineEndpointAngle(fixedPoint, movingPoint);
        }
        else if (IsSnappingEnabled)
        {
            movingPoint = new PointD(
                GridSnap.Snap(movingPoint.X, GridSize, SnapThreshold),
                GridSnap.Snap(movingPoint.Y, GridSize, SnapThreshold));
        }

        var dx = movingPoint.X - fixedPoint.X;
        var dy = movingPoint.Y - fixedPoint.Y;
        var length = double.Hypot(dx, dy);
        if (length < MinObjectSize)
        {
            var ux = length > 1e-6 ? dx / length : 1.0;
            var uy = length > 1e-6 ? dy / length : 0.0;
            movingPoint = new PointD(
                fixedPoint.X + (ux * MinObjectSize),
                fixedPoint.Y + (uy * MinObjectSize));
        }

        var (startEndpoint, endEndpoint) = _resizeHandle == 0
            ? (movingPoint, fixedPoint)
            : (fixedPoint, movingPoint);
        ApplyLineEndpoints(_dragObject.Transform, startEndpoint, endEndpoint);

        if (_visuals.TryGetValue(_dragObject.Id, out var visual))
        {
            UpdateVisual(visual, _dragObject);
        }

        _gestureChanged = true;
        RenderOverlay();
    }

    private static void ApplyLineEndpoints(ObjectTransform transform, PointD start, PointD end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        transform.CenterX = (start.X + end.X) / 2;
        transform.CenterY = (start.Y + end.Y) / 2;
        transform.Width = Math.Abs(dx);
        transform.Height = Math.Abs(dy);
        transform.Rotation = 0;
        transform.FlipH = dx < 0;
        transform.FlipV = dy < 0;
    }

    private static PointD SnapLineEndpointAngle(PointD anchor, PointD target)
    {
        var dx = target.X - anchor.X;
        var dy = target.Y - anchor.Y;
        var length = double.Hypot(dx, dy);
        if (length < 1e-3)
        {
            return target;
        }

        var angle = Math.Atan2(dy, dx);
        var snapped = Math.Round(angle / (Math.PI / 12.0)) * (Math.PI / 12.0);
        return new PointD(
            anchor.X + (Math.Cos(snapped) * length),
            anchor.Y + (Math.Sin(snapped) * length));
    }

    private void ResizeGroup(PointD worldPoint, bool lockAspect)
    {
        if (_dragStartStates.Count == 0 ||
            _groupStartBounds.Width <= 0 ||
            _groupStartBounds.Height <= 0)
        {
            return;
        }

        BreakJointsForGroupTransformIfNeeded();

        var start = _groupStartBounds;
        var handle = _resizeHandle;
        var changesX = handle is 0 or 2 or 3 or 4 or 6 or 7;
        var changesY = handle is 0 or 1 or 2 or 4 or 5 or 6;
        var leftChanging = handle is 0 or 6 or 7;
        var rightChanging = handle is 2 or 3 or 4;
        var topChanging = handle is 0 or 1 or 2;
        var bottomChanging = handle is 4 or 5 or 6;

        var anchorX = leftChanging ? start.Right : rightChanging ? start.X : start.CenterX;
        var anchorY = topChanging ? start.Bottom : bottomChanging ? start.Y : start.CenterY;
        var anchor = new PointD(anchorX, anchorY);

        var scaleX = 1.0;
        if (changesX)
        {
            var startDistance = leftChanging ? anchorX - start.X : start.Right - anchorX;
            var pointerDistance = leftChanging ? anchorX - worldPoint.X : worldPoint.X - anchorX;
            scaleX = startDistance > 0 ? pointerDistance / startDistance : 1;
        }

        var scaleY = 1.0;
        if (changesY)
        {
            var startDistance = topChanging ? anchorY - start.Y : start.Bottom - anchorY;
            var pointerDistance = topChanging ? anchorY - worldPoint.Y : worldPoint.Y - anchorY;
            scaleY = startDistance > 0 ? pointerDistance / startDistance : 1;
        }

        if (lockAspect)
        {
            var uniform = changesX && changesY
                ? Math.Max(scaleX, scaleY)
                : changesX
                    ? scaleX
                    : scaleY;
            scaleX = uniform;
            scaleY = uniform;
        }

        var targetWidth = start.Width * scaleX;
        var targetHeight = start.Height * scaleY;
        if (IsSnappingEnabled && !lockAspect)
        {
            if (changesX)
            {
                targetWidth = GridSnap.Snap(targetWidth, GridSize, SnapThreshold);
            }

            if (changesY)
            {
                targetHeight = GridSnap.Snap(targetHeight, GridSize, SnapThreshold);
            }
        }

        targetWidth = Math.Max(MinObjectSize, targetWidth);
        targetHeight = Math.Max(MinObjectSize, targetHeight);
        scaleX = targetWidth / start.Width;
        scaleY = targetHeight / start.Height;

        if (_groupScaleSession is not null)
        {
            _groupScaleSession.Apply(anchor, scaleX, scaleY, MinObjectSize, lockAspect);
            foreach (var (item, _) in _dragStartStates)
            {
                if (_visuals.TryGetValue(item.Id, out var visual))
                {
                    UpdateVisual(visual, item);
                }
            }
        }
        else
        {
            foreach (var (item, itemStart) in _dragStartStates)
            {
                var target = itemStart.Clone();
                target.ScaleAround(anchor, scaleX, scaleY);
                item.Transform.CenterX = target.CenterX;
                item.Transform.CenterY = target.CenterY;
                item.Transform.Width = Math.Max(MinObjectSize, target.Width);
                item.Transform.Height = Math.Max(MinObjectSize, target.Height);
                if (_visuals.TryGetValue(item.Id, out var visual))
                {
                    UpdateVisual(visual, item);
                }
            }
        }

        _gestureChanged = true;
        RenderOverlay();
    }

    private void RotateSelection(PointD worldPoint, bool snap)
    {
        if (_isGroupTransform)
        {
            RotateGroup(worldPoint, snap);
            return;
        }

        if (_dragObject is null)
        {
            return;
        }

        BreakJointsForTransformIfNeeded();

        var current = AngleFromCenter(_dragObject.Transform, worldPoint);
        var rotation = _startRotation + ((current - _startAngle) * 180 / Math.PI);
        if (snap)
        {
            rotation = Math.Round(rotation / 15) * 15;
        }

        rotation %= 360;
        if (rotation < 0)
        {
            rotation += 360;
        }

        _dragObject.Transform.Rotation = rotation;
        if (_visuals.TryGetValue(_dragObject.Id, out var visual))
        {
            UpdateVisualTransform(visual, _dragObject);
        }

        _gestureChanged = true;
        RenderOverlay();
    }

    private void RotateGroup(PointD worldPoint, bool snap)
    {
        if (_dragStartStates.Count == 0)
        {
            return;
        }

        BreakJointsForGroupTransformIfNeeded();

        var pivot = new PointD(_groupStartBounds.CenterX, _groupStartBounds.CenterY);
        var current = Math.Atan2(worldPoint.Y - pivot.Y, worldPoint.X - pivot.X);
        var degrees = (current - _startAngle) * 180 / Math.PI;
        if (snap)
        {
            degrees = Math.Round(degrees / 15) * 15;
        }

        foreach (var (item, start) in _dragStartStates)
        {
            var target = start.Clone();
            target.RotateAround(pivot, degrees);
            item.Transform.CenterX = target.CenterX;
            item.Transform.CenterY = target.CenterY;
            item.Transform.Rotation = target.Rotation;
            if (_visuals.TryGetValue(item.Id, out var visual))
            {
                UpdateVisualTransform(visual, item);
            }
        }

        if (GroupService.GetSingleGroupId(_viewModel.Selection) is { } groupId)
        {
            _viewModel.Document.GetOrCreateGroup(groupId).Rotation =
                ObjectTransform.NormalizeAngle(_groupStartRotation + degrees);
        }

        _gestureChanged = true;
        RenderOverlay();
    }

    private void FinishTransformGesture()
    {
        if (_gestureChanged && _gestureBeforeJson is not null)
        {
            _viewModel.History.Push(_gestureBeforeJson);
            _viewModel.MarkDirty();
        }

        _gestureBeforeJson = null;
        _gestureChanged = false;
        _dragStartStates.Clear();
        _dragObject = null;
        _isGroupTransform = false;
        _groupStartBounds = default;
        _groupStartRotation = 0;
        _groupScaleSession = null;
        _resizeHandle = -1;
        _jointTranslationSession = null;
        _jointsBrokenForTransform = false;
        _moveSnapSession = null;
        _moveEdgeSnapPreview = null;
        _moveGestureArmed = false;
        _hoveredHandleIndex = -1;
    }

    private void BeginMarquee(Point screenPoint, bool additive)
    {
        HideSelectionActions();
        _dragMode = DragMode.Marquee;
        _dragStartScreen = screenPoint;
        _marqueeAdditive = additive;
        if (!additive)
        {
            _viewModel.ClearSelection();
        }

        _marqueePreview = new Rectangle
        {
            Stroke = new SolidColorBrush(Colors.DodgerBlue),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = new SolidColorBrush(Color.FromArgb(30, 0, 120, 215)),
            IsHitTestVisible = false,
        };
        PreviewCanvas.Children.Clear();
        PreviewCanvas.Children.Add(_marqueePreview);
    }

    private void UpdateMarquee(Point screenPoint)
    {
        if (_marqueePreview is null)
        {
            return;
        }

        var x = Math.Min(_dragStartScreen.X, screenPoint.X);
        var y = Math.Min(_dragStartScreen.Y, screenPoint.Y);
        var width = Math.Abs(screenPoint.X - _dragStartScreen.X);
        var height = Math.Abs(screenPoint.Y - _dragStartScreen.Y);
        Canvas.SetLeft(_marqueePreview, x);
        Canvas.SetTop(_marqueePreview, y);
        _marqueePreview.Width = width;
        _marqueePreview.Height = height;
    }

    private void FinishMarquee(Point screenPoint)
    {
        var start = ScreenToWorld(_dragStartScreen);
        var end = ScreenToWorld(screenPoint);
        var rect = new RectD(
            Math.Min(start.X, end.X),
            Math.Min(start.Y, end.Y),
            Math.Abs(end.X - start.X),
            Math.Abs(end.Y - start.Y));

        var selected = _viewModel.Document.OrderedObjects()
            .Where(item => item.IsVisible && !item.IsLocked)
            .Where(item =>
            {
                var layer = _viewModel.Document.FindLayer(item.LayerId);
                return layer is not null && layer.IsVisible && !layer.IsLocked;
            })
            .Where(item => Intersects(rect, item.WorldBounds))
            .ToList();

        if (_marqueeAdditive)
        {
            foreach (var item in GroupService.ExpandSelectionToGroups(_viewModel.Document, selected))
            {
                if (!_viewModel.Selection.Contains(item))
                {
                    _viewModel.Selection.Add(item);
                }
            }
        }
        else
        {
            _viewModel.SelectMany(selected);
        }

        _marqueePreview = null;
    }

    private static bool Intersects(RectD a, RectD b)
    {
        return a.X <= b.Right && a.Right >= b.X && a.Y <= b.Bottom && a.Bottom >= b.Y;
    }

    private static double AngleFromCenter(ObjectTransform transform, PointD point)
    {
        return Math.Atan2(point.Y - transform.CenterY, point.X - transform.CenterX);
    }

    // ---------------------------------------------------------------- shape / pencil / text

    private void BeginShape(Point screenPoint, PointD worldPoint)
    {
        HideSelectionActions();
        _dragMode = DragMode.Shape;
        _dragStartScreen = screenPoint;
        _dragStartWorld = worldPoint;
        PreviewCanvas.Children.Clear();
        _previewShape = new XamlPath
        {
            Stroke = new SolidColorBrush(Colors.DodgerBlue),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = new SolidColorBrush(Color.FromArgb(55, 79, 156, 255)),
            IsHitTestVisible = false,
        };
        PreviewCanvas.Children.Add(_previewShape);
        UpdateShapePreview(screenPoint);
    }

    private void UpdateShapePreview(Point screenPoint)
    {
        if (_previewShape is null)
        {
            return;
        }

        if (_tool is EditorTool.Line or EditorTool.Arrow)
        {
            var endPoint = screenPoint;
            if (IsKeyDown(VirtualKey.Shift))
            {
                var snapped = SnapLineEndpointAngle(
                    new PointD(_dragStartScreen.X, _dragStartScreen.Y),
                    new PointD(screenPoint.X, screenPoint.Y));
                endPoint = new Point(snapped.X, snapped.Y);
            }

            var geometry = new PathGeometry();
            var figure = new PathFigure
            {
                StartPoint = new Point(_dragStartScreen.X, _dragStartScreen.Y),
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new LineSegment { Point = endPoint });
            geometry.Figures.Add(figure);
            _previewShape.Data = geometry;
            Canvas.SetLeft(_previewShape, 0);
            Canvas.SetTop(_previewShape, 0);
            return;
        }

        var x = Math.Min(_dragStartScreen.X, screenPoint.X);
        var y = Math.Min(_dragStartScreen.Y, screenPoint.Y);
        var width = Math.Abs(screenPoint.X - _dragStartScreen.X);
        var height = Math.Abs(screenPoint.Y - _dragStartScreen.Y);
        if (IsKeyDown(VirtualKey.Shift))
        {
            width = Math.Max(width, height);
            height = width;
        }

        var kind = _tool switch
        {
            EditorTool.RoundedRectangle => ShapeKind.RoundedRectangle,
            EditorTool.Ellipse => ShapeKind.Ellipse,
            EditorTool.Triangle => ShapeKind.Triangle,
            EditorTool.Diamond => ShapeKind.Diamond,
            EditorTool.Pentagon => ShapeKind.Pentagon,
            EditorTool.Hexagon => ShapeKind.Hexagon,
            EditorTool.Star => ShapeKind.Star,
            EditorTool.SpeechBubble => ShapeKind.SpeechBubble,
            _ => ShapeKind.Rectangle,
        };

        Canvas.SetLeft(_previewShape, x);
        Canvas.SetTop(_previewShape, y);
        if (kind == ShapeKind.Ellipse)
        {
            _previewShape.Data = new EllipseGeometry
            {
                Center = new Point(width / 2, height / 2),
                RadiusX = width / 2,
                RadiusY = height / 2,
            };
        }
        else if (kind == ShapeKind.Rectangle)
        {
            _previewShape.Data = new RectangleGeometry { Rect = new Rect(0, 0, width, height) };
        }
        else
        {
            var model = new ShapeObject
            {
                Kind = kind,
                Transform = new ObjectTransform { Width = width, Height = height },
            };
            _previewShape.Data = BuildShapeGeometry(model);
        }
    }

    private void FinishShape(PointD worldPoint)
    {
        PreviewCanvas.Children.Clear();
        _previewShape = null;
        var kind = _tool switch
        {
            EditorTool.Rectangle => ShapeKind.Rectangle,
            EditorTool.RoundedRectangle => ShapeKind.RoundedRectangle,
            EditorTool.Ellipse => ShapeKind.Ellipse,
            EditorTool.Line => ShapeKind.Line,
            EditorTool.Arrow => ShapeKind.Arrow,
            EditorTool.Triangle => ShapeKind.Triangle,
            EditorTool.Diamond => ShapeKind.Diamond,
            EditorTool.Pentagon => ShapeKind.Pentagon,
            EditorTool.Hexagon => ShapeKind.Hexagon,
            EditorTool.Star => ShapeKind.Star,
            EditorTool.SpeechBubble => ShapeKind.SpeechBubble,
            _ => ShapeKind.Rectangle,
        };

        var isLine = kind is ShapeKind.Line or ShapeKind.Arrow;
        var style = GetShapeStyle(kind);
        ObjectTransform transform;

        if (isLine)
        {
            var lineStart = _dragStartWorld;
            var lineEnd = worldPoint;
            if (IsKeyDown(VirtualKey.Shift))
            {
                lineEnd = SnapLineEndpointAngle(lineStart, lineEnd);
            }
            else if (IsSnappingEnabled)
            {
                lineStart = new PointD(
                    GridSnap.Snap(lineStart.X, GridSize, SnapThreshold),
                    GridSnap.Snap(lineStart.Y, GridSize, SnapThreshold));
                lineEnd = new PointD(
                    GridSnap.Snap(lineEnd.X, GridSize, SnapThreshold),
                    GridSnap.Snap(lineEnd.Y, GridSize, SnapThreshold));
            }

            if (double.Hypot(lineEnd.X - lineStart.X, lineEnd.Y - lineStart.Y) < MinObjectSize)
            {
                lineEnd = new PointD(lineStart.X + 160, lineStart.Y);
            }

            transform = new ObjectTransform();
            ApplyLineEndpoints(transform, lineStart, lineEnd);
        }
        else
        {
            var start = _dragStartWorld;
            var width = Math.Abs(worldPoint.X - start.X);
            var height = Math.Abs(worldPoint.Y - start.Y);
            var centerX = (start.X + worldPoint.X) / 2;
            var centerY = (start.Y + worldPoint.Y) / 2;

            if (width < 8 || height < 8)
            {
                width = 160;
                height = 110;
                centerX = start.X;
                centerY = start.Y;
            }

            if (IsSnappingEnabled)
            {
                width = Math.Max(MinObjectSize, GridSnap.Snap(width, GridSize, SnapThreshold));
                height = Math.Max(MinObjectSize, GridSnap.Snap(height, GridSize, SnapThreshold));
                centerX = GridSnap.Snap(centerX, GridSize, SnapThreshold);
                centerY = GridSnap.Snap(centerY, GridSize, SnapThreshold);
            }

            if (IsKeyDown(VirtualKey.Shift))
            {
                width = Math.Max(width, height);
                height = width;
            }

            transform = new ObjectTransform
            {
                CenterX = centerX,
                CenterY = centerY,
                Width = Math.Max(MinObjectSize, width),
                Height = Math.Max(MinObjectSize, height),
            };
        }

        var shape = new ShapeObject
        {
            Kind = kind,
            Fill = style.Fill,
            Stroke = style.Stroke,
            Dash = style.Dash,
            CornerRadius = style.CornerRadius,
            StrokeWidth = isLine ? Math.Max(1, style.StrokeWidth) : style.StrokeWidth,
            IsFilled = !isLine && style.IsFilled,
            IsStroked = isLine || (style.IsStroked && style.StrokeWidth > 0),
            Transform = transform,
        };

        _viewModel.PushUndo();
        _viewModel.AddObject(shape);
        _dragMode = DragMode.None;
        SwitchToSelectAfterDrawIfEnabled();
    }

    private void SwitchToSelectAfterDrawIfEnabled()
    {
        if (_settings.Current.AutoSwitchToSelectAfterDraw && _tool != EditorTool.Select)
        {
            SetTool(EditorTool.Select);
        }
    }

    private void BeginPencil(Point screenPoint, PointD worldPoint)
    {
        HideSelectionActions();
        _dragMode = DragMode.Pencil;
        _dragStartScreen = screenPoint;
        _pencilWorldPoints = [worldPoint];
        PreviewCanvas.Children.Clear();
        _previewPolyline = new Polyline
        {
            Stroke = ColorHelper.Brush(_pencilStroke),
            StrokeThickness = Math.Max(1, _pencilStrokeWidth * _zoom),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
        _previewPolyline.Points.Add(screenPoint);
        PreviewCanvas.Children.Add(_previewPolyline);
    }

    private void AppendPencilPoint(Point screenPoint, PointD worldPoint)
    {
        if (_pencilWorldPoints.Count == 0)
        {
            return;
        }

        var last = _pencilWorldPoints[^1];
        var distance = Math.Sqrt(
            Math.Pow(worldPoint.X - last.X, 2) + Math.Pow(worldPoint.Y - last.Y, 2));
        if (distance * _zoom < 2)
        {
            return;
        }

        _pencilWorldPoints.Add(worldPoint);
        _previewPolyline?.Points.Add(screenPoint);
    }

    private void FinishPencil()
    {
        PreviewCanvas.Children.Clear();
        _previewPolyline = null;
        if (_pencilWorldPoints.Count < 2)
        {
            if (!CanCreateOnCurrentLayer() || _pencilWorldPoints.Count == 0)
            {
                _pencilWorldPoints.Clear();
                _dragMode = DragMode.None;
                return;
            }

            var dotPoint = _pencilWorldPoints[0];
            var dotSize = Math.Max(2, _pencilStrokeWidth);
            var dot = new ShapeObject
            {
                Name = "筆畫",
                Kind = ShapeKind.Ellipse,
                Fill = _pencilStroke,
                IsStroked = false,
                Transform = new ObjectTransform
                {
                    CenterX = dotPoint.X,
                    CenterY = dotPoint.Y,
                    Width = dotSize,
                    Height = dotSize,
                },
            };
            _viewModel.PushUndo();
            _viewModel.AddObject(dot);
            _pencilWorldPoints.Clear();
            _dragMode = DragMode.None;
            SwitchToSelectAfterDrawIfEnabled();
            return;
        }

        var minX = _pencilWorldPoints.Min(p => p.X);
        var minY = _pencilWorldPoints.Min(p => p.Y);
        var maxX = _pencilWorldPoints.Max(p => p.X);
        var maxY = _pencilWorldPoints.Max(p => p.Y);
        var width = Math.Max(1, maxX - minX);
        var height = Math.Max(1, maxY - minY);
        var points = _pencilWorldPoints
            .Select(p => new PointD((p.X - minX) / width, (p.Y - minY) / height))
            .ToList();

        var path = new PathObject
        {
            Points = points,
            Stroke = _pencilStroke,
            StrokeWidth = _pencilStrokeWidth,
            Dash = _pencilDash,
            Transform = new ObjectTransform
            {
                CenterX = (minX + maxX) / 2,
                CenterY = (minY + maxY) / 2,
                Width = width,
                Height = height,
            },
        };

        _viewModel.PushUndo();
        _viewModel.AddObject(path);
        _pencilWorldPoints.Clear();
        _dragMode = DragMode.None;
        SwitchToSelectAfterDrawIfEnabled();
    }

    private async Task AddTextAtAsync(PointD world)
    {
        var text = new TextObject
        {
            Text = "文字",
            Transform = new ObjectTransform
            {
                CenterX = world.X,
                CenterY = world.Y,
                Width = 320,
                Height = 60,
            },
        };
        ApplyTextStyle(text);

        if (!await EditTextAsync(text, commitUndo: false))
        {
            return;
        }

        text.Transform.Height = ExportTextLayout.MeasureContentHeight(text);
        _viewModel.PushUndo();
        _viewModel.AddObject(text);
        SwitchToSelectAfterDrawIfEnabled();
    }

    private async Task<bool> EditTextAsync(TextObject text, bool commitUndo = true)
    {
        var editor = new TextBox
        {
            Text = text.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 180,
            MinWidth = 380,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = CurrentDialogTheme,
            Title = "編輯文字",
            PrimaryButtonText = "確定",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = editor,
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return false;
        }

        if (editor.Text != text.Text)
        {
            if (commitUndo)
            {
                _viewModel.PushUndo();
            }

            text.Text = editor.Text;
            _viewModel.MarkDirty();
        }

        return true;
    }

    // ---------------------------------------------------------------- selection and hit testing

    private SceneObject? HitTestObject(PointD world)
    {
        foreach (var layer in _viewModel.Document.Layers.OrderByDescending(l => l.Order))
        {
            if (!layer.IsVisible || layer.IsLocked)
            {
                continue;
            }

            var hit = _viewModel.Document.ObjectsInLayer(layer.Id)
                .Reverse()
                .FirstOrDefault(item => item.HitTest(world));
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

}

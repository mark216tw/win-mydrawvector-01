using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using MyDrawVector.Controls;
using MyDrawVector.Core.Geometry;
using MyDrawVector.Core.Models;
using MyDrawVector.Core.Serialization;
using MyDrawVector.Services;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using ColorHelper = MyDrawVector.Helpers.ColorHelper;
using PointD = MyDrawVector.Core.Models.PointD;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace MyDrawVector;

public sealed partial class MainWindow
{
    private const double PolygonStartSnapRadius = 12;
    private const double PolygonVertexSnapRadius = 12;
    private const double PolygonEdgeSnapRadius = 10;
    private const double PolygonVertexHitRadius = 10;
    private const double PolygonEdgeHitRadius = 8;
    private const double PolygonDuplicateClickDistance = 5;
    private const string PolygonStyleKey = "Polygon";

    private bool _isDrawingPolygon;
    private bool _isDrawingCurvedPolygon;
    private readonly List<PointD> _polygonDraftPoints = [];
    private readonly List<VertexSnapTarget?> _polygonDraftSnapTargets = [];
    private readonly List<EdgeSnapTarget?> _polygonDraftEdgeSnapTargets = [];
    private PointD _polygonDraftCursorWorld;
    private VertexSnapTarget? _polygonDraftCursorSnap;
    private EdgeSnapTarget? _polygonDraftCursorEdgeSnap;
    private bool _polygonSnapToStart;

    private PolygonObject? _editingPolygon;
    private int _selectedVertexIndex = -1;
    private int _hoveredVertexIndex = -1;
    private (int EdgeIndex, PointD WorldPoint)? _hoveredEdgeHit;
    private List<VertexRef> _jointDragMembers = [];
    private List<JointEditSnapshot> _jointDragSnapshots = [];
    private bool _detachJointsForVertexDrag;
    private VertexSnapTarget? _pendingJointWeldTarget;
    private EdgeSnapTarget? _pendingEdgeSnapTarget;
    private bool _suppressNextPolygonDoubleTap;

    private static bool IsPolygonTool(EditorTool tool)
    {
        return tool is EditorTool.Polygon or EditorTool.CurvedPolygon;
    }

    private ShapeToolStyle GetPolygonStyle()
    {
        if (!_settings.Current.ShapeToolStyles.TryGetValue(PolygonStyleKey, out var style) || style is null)
        {
            style = new ShapeToolStyle();
            _settings.Current.ShapeToolStyles[PolygonStyleKey] = style;
        }

        return style;
    }

    private void SavePolygonStyle(PolygonObject polygon)
    {
        var style = GetPolygonStyle();
        style.Fill = polygon.Fill;
        style.Stroke = polygon.Stroke;
        style.StrokeWidth = polygon.StrokeWidth;
        style.Dash = polygon.Dash;
        style.IsFilled = polygon.IsFilled;
        style.IsStroked = polygon.IsStroked;
    }

    // ---------------------------------------------------------------- rendering

    private void UpdatePolygonPath(XamlPath path, PolygonObject polygon)
    {
        path.Data = BuildPolygonGeometry(polygon);
        path.Fill = polygon.IsFilled ? ColorHelper.Brush(polygon.Fill) : null;
        path.Stroke = polygon.IsStroked ? ColorHelper.Brush(polygon.Stroke) : null;
        path.StrokeThickness = Math.Max(0, polygon.StrokeWidth);
        path.StrokeDashArray = polygon.Dash switch
        {
            "dash" => new DoubleCollection { 4, 2 },
            "dot" => new DoubleCollection { 1, 1 },
            _ => null,
        };
        path.StrokeStartLineCap = PenLineCap.Round;
        path.StrokeEndLineCap = PenLineCap.Round;
        path.StrokeLineJoin = PenLineJoin.Round;
        path.StrokeDashCap = PenLineCap.Round;
    }

    private static Geometry BuildPolygonGeometry(PolygonObject polygon)
    {
        var segments = PolygonGeometry.BuildSegments(polygon);
        return BuildPolygonSegmentsGeometry(segments, isClosed: true);
    }

    private static PathGeometry BuildPolygonSegmentsGeometry(IReadOnlyList<PolygonSegment> segments, bool isClosed)
    {
        var geometry = new PathGeometry();
        if (segments.Count == 0)
        {
            return geometry;
        }

        var figure = new PathFigure
        {
            StartPoint = new Point(segments[0].Start.X, segments[0].Start.Y),
            IsClosed = isClosed,
            IsFilled = isClosed,
        };

        foreach (var seg in segments)
        {
            if (seg.IsCurve)
            {
                figure.Segments.Add(new BezierSegment
                {
                    Point1 = new Point(seg.Control1.X, seg.Control1.Y),
                    Point2 = new Point(seg.Control2.X, seg.Control2.Y),
                    Point3 = new Point(seg.End.X, seg.End.Y),
                });
            }
            else
            {
                figure.Segments.Add(new LineSegment
                {
                    Point = new Point(seg.End.X, seg.End.Y),
                });
            }
        }

        geometry.Figures.Add(figure);
        return geometry;
    }

    // ---------------------------------------------------------------- drawing mode

    private PointD ApplyDraftAngleConstraint(PointD worldPoint, bool constrainAngle)
    {
        var target = worldPoint;
        if (constrainAngle && _polygonDraftPoints.Count > 0)
        {
            var anchor = _polygonDraftPoints[^1];
            var dx = target.X - anchor.X;
            var dy = target.Y - anchor.Y;
            var distance = double.Hypot(dx, dy);
            if (distance > 1e-3)
            {
                var angle = Math.Atan2(dy, dx);
                var snappedAngle = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
                target = new PointD(
                    anchor.X + (Math.Cos(snappedAngle) * distance),
                    anchor.Y + (Math.Sin(snappedAngle) * distance));
            }
        }

        return target;
    }

    private PointD ResolvePolygonDraftPoint(
        PointD worldPoint,
        bool constrainAngle,
        out VertexSnapTarget? snapTarget,
        out EdgeSnapTarget? edgeSnapTarget)
    {
        var target = ApplyDraftAngleConstraint(worldPoint, constrainAngle);
        snapTarget = null;
        edgeSnapTarget = null;

        if (!IsKeyDown(VirtualKey.Menu))
        {
            var tolerance = PolygonVertexSnapRadius / Math.Max(0.0001, _zoom);
            var nearest = VertexJointService.FindNearestVertex(_viewModel.Document, target, tolerance);
            if (nearest is not null)
            {
                snapTarget = nearest;
                return nearest.Value.WorldPoint;
            }

            var edge = EdgeSnapService.FindNearestEdge(
                _viewModel.Document,
                target,
                PolygonEdgeSnapRadius / Math.Max(0.0001, _zoom));
            if (edge is not null)
            {
                edgeSnapTarget = edge;
                return edge.Value.WorldPoint;
            }
        }

        if (IsSnappingEnabled)
        {
            target = new PointD(
                GridSnap.Snap(target.X, GridSize, SnapThreshold),
                GridSnap.Snap(target.Y, GridSize, SnapThreshold));
        }

        return target;
    }

    private bool IsNearDraftStart(Point screenPoint)
    {
        if (_polygonDraftPoints.Count < 3)
        {
            return false;
        }

        var startScreen = WorldToScreen(_polygonDraftPoints[0]);
        return double.Hypot(screenPoint.X - startScreen.X, screenPoint.Y - startScreen.Y) <= PolygonStartSnapRadius;
    }

    private void HandlePolygonDraftClick(Point screenPoint, PointD worldPoint, bool isShift)
    {
        if (!_isDrawingPolygon)
        {
            if (!CanCreateOnCurrentLayer())
            {
                return;
            }

            ExitPolygonEditMode();
            _viewModel.ClearSelection();
            _isDrawingPolygon = true;
            _isDrawingCurvedPolygon = _tool == EditorTool.CurvedPolygon;
            _polygonDraftPoints.Clear();
            _polygonDraftSnapTargets.Clear();
            _polygonDraftEdgeSnapTargets.Clear();
            var firstPoint = ResolvePolygonDraftPoint(
                worldPoint,
                constrainAngle: false,
                out var firstSnap,
                out var firstEdgeSnap);
            _polygonDraftPoints.Add(firstPoint);
            _polygonDraftSnapTargets.Add(firstSnap);
            _polygonDraftEdgeSnapTargets.Add(firstEdgeSnap);
            _polygonDraftCursorWorld = firstPoint;
            _polygonDraftCursorSnap = firstSnap;
            _polygonDraftCursorEdgeSnap = firstEdgeSnap;
            _polygonSnapToStart = false;
            _viewModel.SetStatus("點擊新增頂點，點起點／雙擊／Enter 完成封閉，右鍵／Backspace 退回，Esc 取消");
            RenderOverlay();
            return;
        }

        if (IsNearDraftStart(screenPoint))
        {
            FinishPolygonDraft();
            return;
        }

        if (_polygonDraftPoints.Count > 0)
        {
            var lastScreen = WorldToScreen(_polygonDraftPoints[^1]);
            if (double.Hypot(screenPoint.X - lastScreen.X, screenPoint.Y - lastScreen.Y) <= PolygonDuplicateClickDistance)
            {
                return;
            }
        }

        var nextPoint = ResolvePolygonDraftPoint(worldPoint, isShift, out var nextSnap, out var nextEdgeSnap);
        _polygonDraftPoints.Add(nextPoint);
        _polygonDraftSnapTargets.Add(nextSnap);
        _polygonDraftEdgeSnapTargets.Add(nextEdgeSnap);
        _polygonDraftCursorWorld = nextPoint;
        _polygonDraftCursorSnap = nextSnap;
        _polygonDraftCursorEdgeSnap = nextEdgeSnap;
        _polygonSnapToStart = false;
        RenderOverlay();
    }

    private void UpdatePolygonDraftCursor(Point screenPoint, PointD worldPoint)
    {
        _polygonSnapToStart = IsNearDraftStart(screenPoint);
        if (_polygonSnapToStart)
        {
            _polygonDraftCursorWorld = _polygonDraftPoints[0];
            _polygonDraftCursorSnap = null;
            _polygonDraftCursorEdgeSnap = null;
        }
        else
        {
            _polygonDraftCursorWorld = ResolvePolygonDraftPoint(
                worldPoint,
                IsKeyDown(VirtualKey.Shift),
                out var cursorSnap,
                out var cursorEdgeSnap);
            _polygonDraftCursorSnap = cursorSnap;
            _polygonDraftCursorEdgeSnap = cursorEdgeSnap;
        }

        RenderOverlay();
    }

    private void UndoLastDraftPolygonVertex()
    {
        if (!_isDrawingPolygon)
        {
            return;
        }

        if (_polygonDraftPoints.Count <= 1)
        {
            CancelPolygonDraft();
            return;
        }

        _polygonDraftPoints.RemoveAt(_polygonDraftPoints.Count - 1);
        if (_polygonDraftSnapTargets.Count > _polygonDraftPoints.Count)
        {
            _polygonDraftSnapTargets.RemoveAt(_polygonDraftSnapTargets.Count - 1);
        }

        if (_polygonDraftEdgeSnapTargets.Count > _polygonDraftPoints.Count)
        {
            _polygonDraftEdgeSnapTargets.RemoveAt(_polygonDraftEdgeSnapTargets.Count - 1);
        }

        _polygonSnapToStart = false;
        RenderOverlay();
    }

    private void FinishPolygonDraft()
    {
        if (!_isDrawingPolygon)
        {
            return;
        }

        if (_polygonDraftPoints.Count < 3)
        {
            _viewModel.SetStatus("至少需要 3 個頂點才能建立多邊形");
            return;
        }

        var style = GetPolygonStyle();
        var isCurved = _isDrawingCurvedPolygon;
        var smoothFlags = Enumerable.Repeat(isCurved, _polygonDraftPoints.Count).ToList();
        var polygon = new PolygonObject
        {
            Name = isCurved ? "曲線多邊形" : "直線多邊形",
            Fill = style.Fill,
            Stroke = style.Stroke,
            StrokeWidth = style.StrokeWidth,
            Dash = style.Dash,
            IsFilled = style.IsFilled,
            IsStroked = style.IsStroked,
            Smoothness = 0.5,
        };

        _viewModel.PushUndo();
        var jointIds = BuildDraftJointIds();
        PolygonGeometry.ApplyWorldVertices(polygon, _polygonDraftPoints, smoothFlags, jointIds);

        _isDrawingPolygon = false;
        _polygonDraftPoints.Clear();
        _polygonDraftSnapTargets.Clear();
        _polygonDraftEdgeSnapTargets.Clear();
        _polygonDraftCursorSnap = null;
        _polygonDraftCursorEdgeSnap = null;
        _polygonSnapToStart = false;

        _viewModel.AddObject(polygon);
        SetTool(EditorTool.Select);
        _viewModel.SetStatus(isCurved
            ? "已建立曲線多邊形，點擊即可編輯頂點；靠近其他頂點或邊線會自動吸附"
            : "已建立直線多邊形，點擊即可編輯頂點；靠近其他頂點或邊線會自動吸附");
    }

    private List<string?> BuildDraftJointIds()
    {
        var jointIds = Enumerable.Repeat<string?>(null, _polygonDraftPoints.Count).ToList();

        // Capture existing vertex joints first so later edge insertions cannot shift their indices.
        for (var i = 0; i < _polygonDraftPoints.Count; i++)
        {
            var target = i < _polygonDraftSnapTargets.Count ? _polygonDraftSnapTargets[i] : null;
            if (target is null ||
                target.Value.VertexIndex < 0 ||
                target.Value.VertexIndex >= target.Value.Polygon.Vertices.Count)
            {
                continue;
            }

            var vertex = target.Value.Polygon.Vertices[target.Value.VertexIndex];
            if (string.IsNullOrEmpty(vertex.JointId))
            {
                vertex.JointId = Guid.NewGuid().ToString("N");
            }

            jointIds[i] = vertex.JointId;
        }

        for (var i = 0; i < _polygonDraftPoints.Count; i++)
        {
            if (jointIds[i] is not null)
            {
                continue;
            }

            var edgeTarget = i < _polygonDraftEdgeSnapTargets.Count ? _polygonDraftEdgeSnapTargets[i] : null;
            if (edgeTarget is null)
            {
                continue;
            }

            var jointId = Guid.NewGuid().ToString("N");
            var index = EdgeSnapService.InsertVertexOnEdge(
                edgeTarget.Value.Polygon,
                edgeTarget.Value.WorldPoint,
                jointId);
            if (index >= 0)
            {
                jointIds[i] = jointId;
            }
        }

        return jointIds;
    }

    private void CancelPolygonDraft()
    {
        if (!_isDrawingPolygon)
        {
            return;
        }

        _isDrawingPolygon = false;
        _polygonDraftPoints.Clear();
        _polygonDraftSnapTargets.Clear();
        _polygonDraftEdgeSnapTargets.Clear();
        _polygonDraftCursorSnap = null;
        _polygonDraftCursorEdgeSnap = null;
        _polygonSnapToStart = false;
        RenderOverlay();
    }

    private void RenderPolygonDraftOverlay()
    {
        HideSelectionActions();
        if (_polygonDraftPoints.Count == 0)
        {
            return;
        }

        var accentBrush = new SolidColorBrush(Colors.DodgerBlue);
        var style = GetPolygonStyle();

        // Build preview points (include live cursor if not snapping to start and distinct from last point)
        var previewWorld = new List<PointD>(_polygonDraftPoints);
        if (!_polygonSnapToStart)
        {
            var last = _polygonDraftPoints[^1];
            if (double.Hypot(_polygonDraftCursorWorld.X - last.X, _polygonDraftCursorWorld.Y - last.Y) > 1e-2)
            {
                previewWorld.Add(_polygonDraftCursorWorld);
            }
        }

        var previewScreen = previewWorld.Select(p =>
        {
            var sp = WorldToScreen(p);
            return new PointD(sp.X, sp.Y);
        }).ToList();

        if (previewScreen.Count >= 3)
        {
            var flags = Enumerable.Repeat(_isDrawingCurvedPolygon, previewScreen.Count).ToList();
            var segments = PolygonGeometry.BuildSegments(previewScreen, flags, 0.5, isClosed: true);
            var previewFillColor = ColorHelper.FromHex(style.Fill);
            var translucentFill = new SolidColorBrush(Color.FromArgb((byte)(previewFillColor.A * 0.25), previewFillColor.R, previewFillColor.G, previewFillColor.B));

            var previewPath = new XamlPath
            {
                Data = BuildPolygonSegmentsGeometry(segments, isClosed: true),
                Fill = style.IsFilled ? translucentFill : null,
                Stroke = accentBrush,
                StrokeThickness = 1.75,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            };
            OverlayCanvas.Children.Add(previewPath);
        }
        else if (previewScreen.Count == 2)
        {
            var line = new Line
            {
                X1 = previewScreen[0].X,
                Y1 = previewScreen[0].Y,
                X2 = previewScreen[1].X,
                Y2 = previewScreen[1].Y,
                Stroke = accentBrush,
                StrokeThickness = 1.75,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false,
            };
            OverlayCanvas.Children.Add(line);
        }

        // Draw placed vertex markers
        for (var i = 0; i < _polygonDraftPoints.Count; i++)
        {
            var sp = WorldToScreen(_polygonDraftPoints[i]);
            var isStart = i == 0;
            var isVertexSnap = i < _polygonDraftSnapTargets.Count && _polygonDraftSnapTargets[i] is not null;
            var isEdgeSnap = i < _polygonDraftEdgeSnapTargets.Count && _polygonDraftEdgeSnapTargets[i] is not null;
            var isJoint = isVertexSnap || isEdgeSnap;
            if (isStart && _polygonSnapToStart)
            {
                var snapRing = new Ellipse
                {
                    Width = 20,
                    Height = 20,
                    Fill = new SolidColorBrush(Color.FromArgb(64, 30, 144, 255)),
                    Stroke = accentBrush,
                    StrokeThickness = 2,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(snapRing, sp.X - 10);
                Canvas.SetTop(snapRing, sp.Y - 10);
                OverlayCanvas.Children.Add(snapRing);
            }

            AddVertexHandleVisual(
                sp,
                _isDrawingCurvedPolygon,
                isSelected: isStart,
                isHovered: isStart && _polygonSnapToStart,
                isJoint: isJoint);
        }

        if (_polygonDraftCursorSnap is not null && !_polygonSnapToStart)
        {
            var snapScreen = WorldToScreen(_polygonDraftCursorWorld);
            var snapRing = new Ellipse
            {
                Width = 22,
                Height = 22,
                Fill = new SolidColorBrush(Color.FromArgb(48, 30, 144, 255)),
                Stroke = accentBrush,
                StrokeThickness = 2,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(snapRing, snapScreen.X - 11);
            Canvas.SetTop(snapRing, snapScreen.Y - 11);
            OverlayCanvas.Children.Add(snapRing);
        }
        else if (_polygonDraftCursorEdgeSnap is not null && !_polygonSnapToStart)
        {
            RenderEdgeSnapMarker(_polygonDraftCursorEdgeSnap.Value.WorldPoint);
        }
    }

    // ---------------------------------------------------------------- vertex editing mode

    private void EnterPolygonEditMode(PolygonObject polygon)
    {
        var layer = _viewModel.Document.FindLayer(polygon.LayerId);
        if (polygon.IsLocked || !polygon.IsVisible || layer is null || layer.IsLocked || !layer.IsVisible)
        {
            return;
        }

        CancelPolygonDraft();
        if (_tool != EditorTool.Select)
        {
            SetTool(EditorTool.Select);
        }

        if (_viewModel.Selection.Count != 1 || !ReferenceEquals(_viewModel.Selection[0], polygon))
        {
            _viewModel.Select(polygon, additive: false);
        }

        _editingPolygon = polygon;
        _selectedVertexIndex = -1;
        _hoveredVertexIndex = -1;
        _hoveredEdgeHit = null;
        _hoveredHandleIndex = -1;
        _pendingEdgeSnapTarget = null;
        SyncEditVerticesToggle();
        _viewModel.SetStatus("頂點編輯模式：拖曳頂點或外框控制點可縮放／旋轉、圖形內部拖曳可移動；點擊邊線加點、雙擊切換尖角／平滑、右鍵或 Delete 刪點，按住 Alt 忽略吸附，Esc 完成");
        RenderOverlay();
    }

    private void ExitPolygonEditMode()
    {
        if (_editingPolygon is null)
        {
            return;
        }

        _editingPolygon = null;
        _selectedVertexIndex = -1;
        _hoveredVertexIndex = -1;
        _hoveredEdgeHit = null;
        _hoveredHandleIndex = -1;
        _jointDragMembers = [];
        _jointDragSnapshots = [];
        _detachJointsForVertexDrag = false;
        _pendingJointWeldTarget = null;
        _pendingEdgeSnapTarget = null;
        SyncEditVerticesToggle();
        RenderOverlay();
        UpdateCursor();
    }

    private void EnsureEditingPolygonStillValid()
    {
        if (_editingPolygon is null)
        {
            return;
        }

        if (_viewModel.Selection.Count != 1 || !ReferenceEquals(_viewModel.Selection[0], _editingPolygon))
        {
            _editingPolygon = null;
            _selectedVertexIndex = -1;
            _hoveredVertexIndex = -1;
            _hoveredEdgeHit = null;
            _hoveredHandleIndex = -1;
            _pendingEdgeSnapTarget = null;
            SyncEditVerticesToggle();
            return;
        }

        if (_selectedVertexIndex >= _editingPolygon.Vertices.Count)
        {
            _selectedVertexIndex = -1;
        }

        if (_hoveredVertexIndex >= _editingPolygon.Vertices.Count)
        {
            _hoveredVertexIndex = -1;
        }
    }

    private void SyncEditVerticesToggle()
    {
        if (EditVerticesToggle is null)
        {
            return;
        }

        var prev = _isApplyingInspector;
        _isApplyingInspector = true;
        EditVerticesToggle.IsChecked = _editingPolygon is not null;
        _isApplyingInspector = prev;
    }

    private int HitTestPolygonVertex(PolygonObject polygon, Point screenPoint)
    {
        var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
        var bestIndex = -1;
        var bestDist = PolygonVertexHitRadius;

        for (var i = 0; i < worldVertices.Count; i++)
        {
            var sp = WorldToScreen(worldVertices[i]);
            var dist = double.Hypot(screenPoint.X - sp.X, screenPoint.Y - sp.Y);
            if (dist <= bestDist)
            {
                bestDist = dist;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private (int EdgeIndex, PointD WorldPoint)? HitTestPolygonEdge(PolygonObject polygon, Point screenPoint)
    {
        var world = ScreenToWorld(screenPoint);
        var local = polygon.ToLocal(world);
        var segments = PolygonGeometry.BuildSegments(polygon);
        var hit = PolygonGeometry.FindClosestEdge(local, segments);
        if (hit is null)
        {
            return null;
        }

        var hitWorld = polygon.Transform.LocalToWorld(hit.Value.Point);
        var hitScreen = WorldToScreen(hitWorld);
        var screenDist = double.Hypot(screenPoint.X - hitScreen.X, screenPoint.Y - hitScreen.Y);
        if (screenDist > PolygonEdgeHitRadius)
        {
            return null;
        }

        return (hit.Value.EdgeIndex, hitWorld);
    }

    private bool HandlePolygonEditRightClick(Point screenPoint)
    {
        if (_editingPolygon is null)
        {
            return false;
        }

        var vertexIndex = HitTestPolygonVertex(_editingPolygon, screenPoint);
        if (vertexIndex < 0)
        {
            return false;
        }

        DeletePolygonVertex(_editingPolygon, vertexIndex);
        return true;
    }

    private bool HandlePolygonEditPointerPressed(Point screenPoint, Pointer pointer)
    {
        if (_editingPolygon is null)
        {
            return false;
        }

        var polygon = _editingPolygon;
        var world = ScreenToWorld(screenPoint);
        var vertexIndex = HitTestPolygonVertex(polygon, screenPoint);
        if (vertexIndex >= 0)
        {
            _selectedVertexIndex = vertexIndex;
            BeginPolygonVertexDrag(polygon, vertexIndex, pointer);
            RenderOverlay();
            return true;
        }

        var handle = HitTestHandle(polygon, screenPoint);
        if (handle >= 0)
        {
            _selectedVertexIndex = -1;
            _hoveredVertexIndex = -1;
            _hoveredEdgeHit = null;
            _pendingEdgeSnapTarget = null;
            _hoveredHandleIndex = handle;
            BeginTransformGesture(handle, screenPoint, world);
            CanvasHost.CapturePointer(pointer);
            RenderOverlay();
            return true;
        }

        var edgeHit = HitTestPolygonEdge(polygon, screenPoint);
        if (edgeHit is not null)
        {
            var insertIndex = edgeHit.Value.EdgeIndex + 1;
            var worldPoints = PolygonGeometry.GetWorldVertices(polygon);
            var smoothFlags = polygon.Vertices.Select(v => v.IsSmooth).ToList();
            var jointIds = polygon.Vertices.Select(v => v.JointId).ToList();
            var segStartSmooth = smoothFlags[edgeHit.Value.EdgeIndex];
            var segEndSmooth = smoothFlags[(edgeHit.Value.EdgeIndex + 1) % smoothFlags.Count];
            var newIsSmooth = segStartSmooth || segEndSmooth;

            _gestureBeforeJson = DocumentSerializer.SerializeCompact(_viewModel.Document);
            _gestureChanged = true;

            worldPoints.Insert(insertIndex, edgeHit.Value.WorldPoint);
            smoothFlags.Insert(insertIndex, newIsSmooth);
            jointIds.Insert(insertIndex, null);
            PolygonGeometry.ApplyWorldVertices(polygon, worldPoints, smoothFlags, jointIds);
            UpdatePolygonVisualImmediate(polygon);

            _selectedVertexIndex = insertIndex;
            _hoveredVertexIndex = insertIndex;
            _hoveredEdgeHit = null;
            _hoveredHandleIndex = -1;
            _jointDragMembers = [new VertexRef(polygon, insertIndex)];
            _jointDragSnapshots = VertexJointService.CreateSnapshots(_jointDragMembers);
            _pendingJointWeldTarget = null;
            _pendingEdgeSnapTarget = null;
            _dragMode = DragMode.PolygonVertex;
            _suppressNextPolygonDoubleTap = true;
            CanvasHost.CapturePointer(pointer);
            RenderOverlay();
            return true;
        }

        if (polygon.HitTest(world))
        {
            _selectedVertexIndex = -1;
            _hoveredVertexIndex = -1;
            _hoveredEdgeHit = null;
            _hoveredHandleIndex = -1;
            BeginMoveGesture(screenPoint, world);
            CanvasHost.CapturePointer(pointer);
            RenderOverlay();
            return true;
        }

        ExitPolygonEditMode();
        return false;
    }

    private void BeginPolygonVertexDrag(PolygonObject polygon, int vertexIndex, Pointer pointer)
    {
        _gestureBeforeJson = DocumentSerializer.SerializeCompact(_viewModel.Document);
        _gestureChanged = false;
        _selectedVertexIndex = vertexIndex;
        _hoveredEdgeHit = null;
        _hoveredHandleIndex = -1;
        _detachJointsForVertexDrag = false;
        _pendingEdgeSnapTarget = null;
        var members = VertexJointService.CollectJointMembers(_viewModel.Document, polygon, vertexIndex);
        if (members.Any(member => !VertexJointService.IsEditable(_viewModel.Document, member.Polygon)))
        {
            _jointDragMembers = [];
            _jointDragSnapshots = [];
            _pendingJointWeldTarget = null;
            _pendingEdgeSnapTarget = null;
            _gestureBeforeJson = null;
            _viewModel.SetStatus("共用點包含鎖定或隱藏的圖形，請先解鎖或顯示後再編輯");
            return;
        }

        _jointDragMembers = members;
        _jointDragSnapshots = VertexJointService.CreateSnapshots(_jointDragMembers);
        _pendingJointWeldTarget = null;
        _pendingEdgeSnapTarget = null;
        _dragMode = DragMode.PolygonVertex;
        CanvasHost.CapturePointer(pointer);
    }

    private void DragPolygonVertex(PointD worldPoint)
    {
        if (_editingPolygon is null || _selectedVertexIndex < 0 || _jointDragSnapshots.Count == 0)
        {
            return;
        }

        var editingSnapshot = _jointDragSnapshots.FirstOrDefault(
            snapshot => ReferenceEquals(snapshot.Polygon, _editingPolygon));
        if (editingSnapshot is null ||
            _selectedVertexIndex < 0 ||
            _selectedVertexIndex >= editingSnapshot.WorldPoints.Count)
        {
            return;
        }

        var target = worldPoint;
        var altHeld = IsKeyDown(VirtualKey.Menu);
        var snappingAllowed = !altHeld && !_detachJointsForVertexDrag;
        VertexSnapTarget? weldTarget = null;
        EdgeSnapTarget? edgeTarget = null;

        if (snappingAllowed)
        {
            var excluded = new HashSet<VertexRef>(_jointDragMembers);
            var tolerance = PolygonVertexSnapRadius / Math.Max(0.0001, _zoom);
            var nearest = VertexJointService.FindNearestVertex(
                _viewModel.Document,
                target,
                tolerance,
                excluded);
            if (nearest is not null)
            {
                weldTarget = nearest;
                target = nearest.Value.WorldPoint;
            }
            else
            {
                var excludedPolygons = new HashSet<PolygonObject>(
                    _jointDragMembers.Select(member => member.Polygon),
                    ReferenceEqualityComparer.Instance);
                var edge = EdgeSnapService.FindNearestEdge(
                    _viewModel.Document,
                    target,
                    PolygonEdgeSnapRadius / Math.Max(0.0001, _zoom),
                    excludedPolygons);
                if (edge is not null)
                {
                    edgeTarget = edge;
                    target = edge.Value.WorldPoint;
                }
            }
        }

        if (weldTarget is null && edgeTarget is null && snappingAllowed && IsSnappingEnabled)
        {
            target = new PointD(
                GridSnap.Snap(target.X, GridSize, SnapThreshold),
                GridSnap.Snap(target.Y, GridSize, SnapThreshold));
        }

        var previous = editingSnapshot.WorldPoints[_selectedVertexIndex];
        if (Math.Abs(target.X - previous.X) < 1e-4 && Math.Abs(target.Y - previous.Y) < 1e-4)
        {
            _pendingJointWeldTarget = weldTarget;
            _pendingEdgeSnapTarget = edgeTarget;
            if (weldTarget is not null || edgeTarget is not null)
            {
                RenderOverlay();
            }

            return;
        }

        if (altHeld && !_detachJointsForVertexDrag)
        {
            _detachJointsForVertexDrag = true;
            if (VertexJointService.Unweld(_editingPolygon, _selectedVertexIndex))
            {
                editingSnapshot.JointIds[_selectedVertexIndex] = null;
                _gestureChanged = true;
                _viewModel.SetStatus("按住 Alt 拖曳頂點已解除共用點");
            }
        }

        if (_detachJointsForVertexDrag)
        {
            VertexJointService.MoveMember(editingSnapshot, _selectedVertexIndex, target);
            UpdatePolygonVisualImmediate(_editingPolygon);
        }
        else
        {
            VertexJointService.MoveMembers(_jointDragSnapshots, target);
            foreach (var snapshot in _jointDragSnapshots)
            {
                UpdatePolygonVisualImmediate(snapshot.Polygon);
            }
        }

        _pendingJointWeldTarget = weldTarget;
        _pendingEdgeSnapTarget = edgeTarget;
        _gestureChanged = true;
        RenderOverlay();
    }

    private void FinishPolygonVertexDrag()
    {
        if (_editingPolygon is not null && _pendingJointWeldTarget is not null)
        {
            var welded = VertexJointService.Weld(
                _viewModel.Document,
                new VertexRef(_editingPolygon, _selectedVertexIndex),
                new VertexRef(
                    _pendingJointWeldTarget.Value.Polygon,
                    _pendingJointWeldTarget.Value.VertexIndex),
                _pendingJointWeldTarget.Value.WorldPoint);
            if (!string.IsNullOrEmpty(welded))
            {
                _gestureChanged = true;
                RenderAll();
            }
        }
        else if (_editingPolygon is not null && _pendingEdgeSnapTarget is not null)
        {
            var edgeTarget = _pendingEdgeSnapTarget.Value;
            if (EdgeSnapService.WeldVertexToEdge(
                _viewModel.Document,
                _editingPolygon,
                _selectedVertexIndex,
                edgeTarget) is not null)
            {
                _gestureChanged = true;
                _viewModel.SetStatus("已將頂點吸附到邊線並建立共用點");
                RenderAll();
            }
        }

        if (_gestureChanged && _gestureBeforeJson is not null)
        {
            _viewModel.History.Push(_gestureBeforeJson);
            _viewModel.MarkDirty();
        }

        _gestureBeforeJson = null;
        _gestureChanged = false;
        _jointDragMembers = [];
        _jointDragSnapshots = [];
        _detachJointsForVertexDrag = false;
        _pendingJointWeldTarget = null;
        _pendingEdgeSnapTarget = null;
    }

    private void UpdatePolygonEditHover(Point screenPoint)
    {
        if (_editingPolygon is null)
        {
            return;
        }

        var prevVertex = _hoveredVertexIndex;
        var prevEdge = _hoveredEdgeHit;
        var prevHandle = _hoveredHandleIndex;

        _hoveredVertexIndex = HitTestPolygonVertex(_editingPolygon, screenPoint);
        if (_hoveredVertexIndex >= 0)
        {
            _hoveredEdgeHit = null;
            _hoveredHandleIndex = -1;
            CanvasHost.SetCursor(InputSystemCursorShape.Hand);
        }
        else
        {
            var handle = HitTestHandle(_editingPolygon, screenPoint);
            if (handle >= 0)
            {
                _hoveredEdgeHit = null;
                _hoveredHandleIndex = handle;
                CanvasHost.SetCursor(GetHandleCursor(handle));
            }
            else
            {
                _hoveredHandleIndex = -1;
                _hoveredEdgeHit = HitTestPolygonEdge(_editingPolygon, screenPoint);
                CanvasHost.SetCursor(_hoveredEdgeHit is not null
                    ? InputSystemCursorShape.Cross
                    : InputSystemCursorShape.Arrow);
            }
        }

        var edgeChanged = (prevEdge is null) != (_hoveredEdgeHit is null)
            || (prevEdge is not null && _hoveredEdgeHit is not null &&
                (prevEdge.Value.EdgeIndex != _hoveredEdgeHit.Value.EdgeIndex ||
                 double.Hypot(prevEdge.Value.WorldPoint.X - _hoveredEdgeHit.Value.WorldPoint.X,
                     prevEdge.Value.WorldPoint.Y - _hoveredEdgeHit.Value.WorldPoint.Y) > 0.5));

        if (prevVertex != _hoveredVertexIndex || prevHandle != _hoveredHandleIndex || edgeChanged)
        {
            RenderOverlay();
        }
    }

    private void TogglePolygonVertexSmooth(PolygonObject polygon, int vertexIndex)
    {
        if (vertexIndex < 0 || vertexIndex >= polygon.Vertices.Count)
        {
            return;
        }

        _viewModel.PushUndo();
        polygon.Vertices[vertexIndex].IsSmooth = !polygon.Vertices[vertexIndex].IsSmooth;
        _selectedVertexIndex = vertexIndex;
        _viewModel.MarkDirty();
        _viewModel.SetStatus(polygon.Vertices[vertexIndex].IsSmooth ? "頂點已切換為平滑曲線" : "頂點已切換為直線尖角");
    }

    private void DeletePolygonVertex(PolygonObject polygon, int vertexIndex)
    {
        if (vertexIndex < 0 || vertexIndex >= polygon.Vertices.Count)
        {
            return;
        }

        if (polygon.Vertices.Count <= 3)
        {
            _viewModel.SetStatus("多邊形至少需要保留 3 個頂點");
            return;
        }

        _viewModel.PushUndo();
        var worldPoints = PolygonGeometry.GetWorldVertices(polygon);
        var smoothFlags = polygon.Vertices.Select(v => v.IsSmooth).ToList();
        var jointIds = polygon.Vertices.Select(v => v.JointId).ToList();
        worldPoints.RemoveAt(vertexIndex);
        smoothFlags.RemoveAt(vertexIndex);
        jointIds.RemoveAt(vertexIndex);
        PolygonGeometry.ApplyWorldVertices(polygon, worldPoints, smoothFlags, jointIds);
        _selectedVertexIndex = Math.Min(vertexIndex, polygon.Vertices.Count - 1);
        _hoveredVertexIndex = -1;
        _hoveredEdgeHit = null;
        _viewModel.MarkDirty();
    }

    private void ConvertPolygonVertices(bool smooth)
    {
        if (PrimarySelection is not PolygonObject polygon)
        {
            return;
        }

        if (polygon.Vertices.All(v => v.IsSmooth == smooth))
        {
            return;
        }

        _viewModel.PushUndo();
        foreach (var vertex in polygon.Vertices)
        {
            vertex.IsSmooth = smooth;
        }

        _viewModel.MarkDirty();
        _viewModel.SetStatus(smooth ? "已將全部頂點轉為平滑曲線" : "已將全部頂點轉為直線尖角");
    }

    private void UpdatePolygonVisualImmediate(PolygonObject polygon)
    {
        if (_visuals.TryGetValue(polygon.Id, out var visual))
        {
            UpdateVisual(visual, polygon);
        }
    }

    private void RenderPolygonEditOverlay(PolygonObject polygon)
    {
        HideSelectionActions();
        RenderSelectionTransformOverlay(polygon);
        var accentBrush = new SolidColorBrush(Colors.DodgerBlue);

        // Draw screen-space contour guide
        var segments = PolygonGeometry.BuildSegments(polygon);
        var screenSegments = new List<PolygonSegment>(segments.Count);
        foreach (var seg in segments)
        {
            var s = WorldToScreen(polygon.Transform.LocalToWorld(seg.Start));
            var e = WorldToScreen(polygon.Transform.LocalToWorld(seg.End));
            if (seg.IsCurve)
            {
                var c1 = WorldToScreen(polygon.Transform.LocalToWorld(seg.Control1));
                var c2 = WorldToScreen(polygon.Transform.LocalToWorld(seg.Control2));
                screenSegments.Add(new PolygonSegment(
                    new PointD(s.X, s.Y),
                    new PointD(e.X, e.Y),
                    true,
                    new PointD(c1.X, c1.Y),
                    new PointD(c2.X, c2.Y)));
            }
            else
            {
                screenSegments.Add(new PolygonSegment(
                    new PointD(s.X, s.Y),
                    new PointD(e.X, e.Y),
                    false,
                    new PointD(s.X, s.Y),
                    new PointD(e.X, e.Y)));
            }
        }

        var guidePath = new XamlPath
        {
            Data = BuildPolygonSegmentsGeometry(screenSegments, isClosed: true),
            Fill = null,
            Stroke = accentBrush,
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            IsHitTestVisible = false,
        };
        OverlayCanvas.Children.Add(guidePath);

        // Draw hovered edge insertion preview point
        if (_hoveredEdgeHit is not null && _dragMode == DragMode.None)
        {
            var sp = WorldToScreen(_hoveredEdgeHit.Value.WorldPoint);
            var insertPreview = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = new SolidColorBrush(Color.FromArgb(180, 30, 144, 255)),
                Stroke = new SolidColorBrush(Colors.White),
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(insertPreview, sp.X - 5);
            Canvas.SetTop(insertPreview, sp.Y - 5);
            OverlayCanvas.Children.Add(insertPreview);
        }

        // Draw vertex handles (square = sharp corner, circle = smooth curve, orange dot = shared joint)
        var worldVertices = PolygonGeometry.GetWorldVertices(polygon);
        for (var i = 0; i < worldVertices.Count; i++)
        {
            var sp = WorldToScreen(worldVertices[i]);
            var isSmooth = polygon.Vertices[i].IsSmooth;
            var isSelected = i == _selectedVertexIndex;
            var isHovered = i == _hoveredVertexIndex;
            var isJoint = !string.IsNullOrEmpty(polygon.Vertices[i].JointId);
            AddVertexHandleVisual(sp, isSmooth, isSelected, isHovered, isJoint);
        }

        if (_pendingEdgeSnapTarget is not null)
        {
            RenderEdgeSnapMarker(_pendingEdgeSnapTarget.Value.WorldPoint);
        }

        RenderMoveEdgeSnapPreview();
    }

    private void AddVertexHandleVisual(
        Point screenPoint,
        bool isSmooth,
        bool isSelected,
        bool isHovered,
        bool isJoint = false)
    {
        var size = isSelected || isHovered ? 12.0 : 10.0;
        var half = size / 2.0;
        var accent = new SolidColorBrush(Colors.DodgerBlue);
        var jointBrush = new SolidColorBrush(Color.FromArgb(255, 240, 128, 0));
        var fill = isSelected
            ? accent
            : isHovered
                ? new SolidColorBrush(Color.FromArgb(255, 219, 234, 254))
                : new SolidColorBrush(Colors.White);
        var stroke = isSelected
            ? new SolidColorBrush(Colors.White)
            : isJoint
                ? jointBrush
                : accent;

        Shape handle = isSmooth
            ? new Ellipse
            {
                Width = size,
                Height = size,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = 2,
                IsHitTestVisible = false,
            }
            : new Rectangle
            {
                Width = size,
                Height = size,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = 2,
                IsHitTestVisible = false,
            };

        Canvas.SetLeft(handle, screenPoint.X - half);
        Canvas.SetTop(handle, screenPoint.Y - half);
        OverlayCanvas.Children.Add(handle);

        if (isJoint)
        {
            var dot = new Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = jointBrush,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(dot, screenPoint.X - 2);
            Canvas.SetTop(dot, screenPoint.Y - 2);
            OverlayCanvas.Children.Add(dot);
        }
    }

    // ---------------------------------------------------------------- inspector events

    private void EditVerticesToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingInspector)
        {
            return;
        }

        if (EditVerticesToggle.IsChecked == true && PrimarySelection is PolygonObject polygon)
        {
            EnterPolygonEditMode(polygon);
        }
        else
        {
            ExitPolygonEditMode();
        }
    }

    private void ConvertAllStraight_Click(object sender, RoutedEventArgs e)
    {
        ConvertPolygonVertices(smooth: false);
    }

    private void ConvertAllCurved_Click(object sender, RoutedEventArgs e)
    {
        ConvertPolygonVertices(smooth: true);
    }

    private void UnweldVertex_Click(object sender, RoutedEventArgs e)
    {
        if (_editingPolygon is null ||
            _selectedVertexIndex < 0 ||
            _selectedVertexIndex >= _editingPolygon.Vertices.Count)
        {
            _viewModel.SetStatus("請先進入頂點編輯模式並選取頂點");
            return;
        }

        if (_editingPolygon.Vertices[_selectedVertexIndex].JointId is null)
        {
            _viewModel.SetStatus("此頂點沒有共用點");
            return;
        }

        _viewModel.PushUndo();
        VertexJointService.Unweld(_editingPolygon, _selectedVertexIndex);
        _viewModel.MarkDirty();
        _viewModel.SetStatus("已解除共用點");
        RenderOverlay();
    }

    private void PolygonSmoothnessSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isApplyingInspector || PrimarySelection is not PolygonObject polygon)
        {
            return;
        }

        var percent = Math.Clamp(Math.Round(e.NewValue), 0, 100);
        ApplyPolygonSmoothness(polygon, percent);
    }

    private void PolygonSmoothnessSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        // Smoothness changes already push coalesced undo entries in ApplyPolygonSmoothness.
    }

    private void PolygonSmoothnessBox_ValueChanged(object? sender, NumericFieldValueChangedEventArgs args)
    {
        if (_isApplyingInspector || PrimarySelection is not PolygonObject polygon || double.IsNaN(args.Value))
        {
            return;
        }

        var percent = Math.Clamp(Math.Round(args.Value), 0, 100);
        ApplyPolygonSmoothness(polygon, percent);
    }

    private void ApplyPolygonSmoothness(PolygonObject polygon, double percent)
    {
        var smoothness = percent / 100.0;
        if (Math.Abs(polygon.Smoothness - smoothness) < 1e-4)
        {
            return;
        }

        _viewModel.PushUndo("polygonSmoothness");
        polygon.Smoothness = smoothness;

        _isApplyingInspector = true;
        PolygonSmoothnessSlider.Value = percent;
        PolygonSmoothnessBox.Value = percent;
        PolygonSmoothnessValueText.Text = $"{percent:0}%";
        _isApplyingInspector = false;

        _viewModel.MarkDirty();
    }
}

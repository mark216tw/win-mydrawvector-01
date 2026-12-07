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

public sealed partial class MainWindow : Window
{
    private const double MinObjectSize = 8;
    private const double HandleRadius = 9;
    private const double GridSize = 20;
    private const double MajorGridSize = 100;
    private const double SnapThreshold = 8;
    private const double MoveDragThreshold = 4;
    private const double MinimumVisiblePage = 40;
    private const int VkOemPlus = 0xBB;
    private const int VkOemMinus = 0xBD;
    private const string MoreShapesGlyph = "\uED58";

    private static readonly Dictionary<EditorTool, string> MoreShapeIconTemplates = new()
    {
        [EditorTool.RoundedRectangle] = "RoundedRectangleToolIconTemplate",
        [EditorTool.Arrow] = "ArrowToolIconTemplate",
        [EditorTool.Triangle] = "TriangleToolIconTemplate",
        [EditorTool.Diamond] = "DiamondToolIconTemplate",
        [EditorTool.Pentagon] = "PentagonToolIconTemplate",
        [EditorTool.Hexagon] = "HexagonToolIconTemplate",
        [EditorTool.Star] = "StarToolIconTemplate",
        [EditorTool.SpeechBubble] = "SpeechBubbleToolIconTemplate",
        [EditorTool.Polygon] = "PolygonToolIconTemplate",
        [EditorTool.CurvedPolygon] = "CurvedPolygonToolIconTemplate",
    };

    private static readonly string[] CuratedFonts =
    [
        "Microsoft JhengHei",
        "Microsoft JhengHei UI",
        "標楷體",
        "新細明體",
        "微軟雅黑",
        "Segoe UI",
        "Arial",
        "Times New Roman",
        "Calibri",
        "Verdana",
        "Comic Sans MS",
        "Consolas",
    ];

    private static readonly string[] AccentResourceKeys =
    [
        "SystemAccentColor",
        "SystemAccentColorLight1",
        "SystemAccentColorLight2",
        "SystemAccentColorLight3",
        "SystemAccentColorDark1",
        "SystemAccentColorDark2",
        "SystemAccentColorDark3",
        "AccentFillColorDefaultBrush",
        "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiaryBrush",
        "AccentFillColorDisabledBrush",
        "AccentTextFillColorPrimaryBrush",
        "AccentTextFillColorSecondaryBrush",
        "AccentTextFillColorTertiaryBrush",
        "AccentTextFillColorDisabledBrush",
        "AccentFillColorSelectedTextBackgroundBrush",
        "TextOnAccentFillColorSelectedTextBrush",
        "TextOnAccentFillColorPrimaryBrush",
        "TextOnAccentFillColorSecondaryBrush",
        "TextOnAccentFillColorDisabledBrush",
        "AccentButtonForeground",
        "AccentButtonForegroundPointerOver",
        "AccentButtonForegroundPressed",
        "AccentButtonForegroundDisabled",
    ];

    private readonly EditorViewModel _viewModel;
    private readonly FileService _fileService;
    private readonly ImageAssetStore _assets;
    private readonly FileAssociationService _association;
    private readonly SettingsService _settings;
    private readonly AutosaveService _autosave;
    private readonly ILogger<MainWindow> _logger;
    private readonly ResourceLoader _resourceLoader = new();
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly AppWindow _appWindow;
    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _deleteToastTimer;
    private readonly DispatcherTimer _exportToastTimer;
    private string? _lastExportedFilePath;
    private readonly CanvasOverlayRenderer _overlayRenderer = new();
    private readonly Dictionary<string, FrameworkElement> _visuals = new(StringComparer.Ordinal);
    private readonly Dictionary<EditorTool, ToggleButton> _toolButtons = new();
    private readonly Dictionary<string, Button> _canvasBackgroundButtons = new(StringComparer.Ordinal);
    private readonly List<string> _fonts = [.. CuratedFonts];

    private EditorTool _tool = EditorTool.Select;
    private DragMode _dragMode;
    private double _zoom = 1;
    private Vector2 _pan;
    private bool _hasFitted;
    private bool _isLoaded;
    private bool _isApplyingInspector;
    private DateTime _colorGuardUntil;
    private string _themeColor = AppThemePalette.DefaultId;
    private bool _isApplyingZoom;
    private bool _isPanning;
    private bool _isClosingForDraft;
    private bool _isAutosaving;
    private bool _isPickingImage;
    private bool _allowClose;
    private readonly SemaphoreSlim _autosaveGate = new(1, 1);
    private readonly UISettings _uiSettings = new();
    private readonly RectangleGeometry _objectClip = new();
    private readonly RectangleGeometry _previewClip = new();
    private string _themeMode = "System";
    private bool _gestureChanged;
    private string? _startupFile;
    private string? _gestureBeforeJson;
    private int _lastAutosavedVersion = -1;
    private double _gridWidth = -1;
    private double _gridHeight = -1;
    private bool _gridShowGrid;
    private bool _gridInitialized;
    private Size _selectionActionsSize;
    private bool _selectionActionsMulti;
    private double _selectionActionsScale = -1;
    private bool _selectionActionsMeasured;
    private string _pencilStroke = "#FF1F2937";
    private double _pencilStrokeWidth = 3;
    private string _pencilDash = "solid";
    private bool _suppressInspectorAutoSwitch;

    private Point _panStart;
    private Vector2 _panOrigin;
    private Point _dragStartScreen;
    private PointD _dragStartWorld;
    private int _resizeHandle = -1;
    private double _startAngle;
    private double _startRotation;
    private List<(SceneObject Object, ObjectTransform Transform)> _dragStartStates = [];
    private SceneObject? _dragObject;
    private bool _isGroupTransform;
    private RectD _groupStartBounds;
    private double _groupStartRotation;
    private GroupScaleSession? _groupScaleSession;
    private JointTranslationSession? _jointTranslationSession;
    private bool _jointsBrokenForTransform;
    private int _hoveredHandleIndex = -1;
    private MoveSnapSession? _moveSnapSession;
    private PointD? _moveEdgeSnapPreview;
    private bool _moveGestureArmed;
    private List<SceneObject> _objectClipboard = [];
    private List<PointD> _pencilWorldPoints = [];
    private XamlPath? _previewShape;
    private Polyline? _previewPolyline;
    private Rectangle? _marqueePreview;
    private bool _marqueeAdditive;

    public MainWindow(
        EditorViewModel viewModel,
        FileService fileService,
        ImageAssetStore assets,
        FileAssociationService association,
        SettingsService settings,
        AutosaveService autosave,
        ILogger<MainWindow> logger)
    {
        _viewModel = viewModel;
        _fileService = fileService;
        _assets = assets;
        _association = association;
        _settings = settings;
        _autosave = autosave;
        _logger = logger;
        _pencilStroke = settings.Current.PencilStroke;
        _pencilStrokeWidth = settings.Current.PencilStrokeWidth;
        _pencilDash = settings.Current.PencilDash;
        _themeMode = settings.Current.ThemeMode;
        _themeColor = settings.Current.ThemeColor;
        ApplyThemeColor();

        InitializeComponent();
        InitializeToolButtons();
        InitializeFillPresetColors();
        InitializeCanvasBackgroundColors();
        _isApplyingZoom = true;
        ZoomSlider.Maximum = 800;
        ZoomSlider.Minimum = 10;
        ZoomSlider.Value = 100;
        _isApplyingZoom = false;

        _appWindow = GetAppWindow();
        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _autosaveTimer.Tick += AutosaveTimer_Tick;
        _deleteToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _deleteToastTimer.Tick += (_, _) => HideDeleteToast();
        _exportToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _exportToastTimer.Tick += (_, _) => HideExportToast();
        InitializeWindow();
        InitializeEvents();

        _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;
        ApplyTheme();
        FontFamilyCombo.ItemsSource = _fonts;
        BuildRecentFilesMenu();
        SetAccessibleNames();

        UpdateCursor();

        _viewModel.DocumentChanged += (_, _) => RenderAll();
        _viewModel.SelectionChanged += (_, _) =>
        {
            RenderOverlay();
            UpdateInspector();
            if (!_suppressInspectorAutoSwitch && _viewModel.Selection.Count > 0)
            {
                InspectorTabs.SelectedItem = InspectorObjectTab;
            }

            UpdateChrome();
        };

        RenderAll();
    }

    public async Task OpenFileFromStartupAsync(string path)
    {
        if (_isLoaded)
        {
            await OpenPathAsync(path, confirm: false);
        }
        else
        {
            _startupFile = path;
        }
    }

    public async Task OpenFileFromActivationAsync(string path)
    {
        if (_isLoaded)
        {
            await OpenPathAsync(path, confirm: true);
        }
        else
        {
            _startupFile = path;
        }
    }

    private AppWindow GetAppWindow()
    {
        var handle = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle);
        return AppWindow.GetFromWindowId(windowId);
    }

    private void InitializeWindow()
    {
        try
        {
            var iconPath = IOPath.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath))
            {
                _appWindow.SetIcon(iconPath);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Unable to set window icon");
        }

        var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Clamp(_settings.Current.WindowWidth, 1024, Math.Max(1024, area.Width));
        var height = Math.Clamp(_settings.Current.WindowHeight, 700, Math.Max(700, area.Height));
        var x = _settings.Current.WindowX < 0
            ? area.X + ((area.Width - width) / 2)
            : Math.Clamp(_settings.Current.WindowX, area.X, area.X + Math.Max(0, area.Width - width));
        var y = _settings.Current.WindowY < 0
            ? area.Y + ((area.Height - height) / 2)
            : Math.Clamp(_settings.Current.WindowY, area.Y, area.Y + Math.Max(0, area.Height - height));

        _appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        if (_appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 1024;
            presenter.PreferredMinimumHeight = 700;
            if (_settings.Current.IsWindowMaximized)
            {
                presenter.Maximize();
            }
        }
    }

    private void InitializeEvents()
    {
        _appWindow.Closing += OnAppWindowClosing;
        Closed += OnWindowClosed;
    }

    private void SetAccessibleNames()
    {
        AutomationProperties.SetName(OpacitySlider, "物件透明度");
    }

    private void InitializeToolButtons()
    {
        _toolButtons[EditorTool.Select] = SelectToolButton;
        _toolButtons[EditorTool.Rectangle] = RectangleToolButton;
        _toolButtons[EditorTool.RoundedRectangle] = RoundedRectangleToolButton;
        _toolButtons[EditorTool.Ellipse] = EllipseToolButton;
        _toolButtons[EditorTool.Line] = LineToolButton;
        _toolButtons[EditorTool.Arrow] = ArrowToolButton;
        _toolButtons[EditorTool.Triangle] = TriangleToolButton;
        _toolButtons[EditorTool.Diamond] = DiamondToolButton;
        _toolButtons[EditorTool.Pentagon] = PentagonToolButton;
        _toolButtons[EditorTool.Hexagon] = HexagonToolButton;
        _toolButtons[EditorTool.Star] = StarToolButton;
        _toolButtons[EditorTool.SpeechBubble] = SpeechBubbleToolButton;
        _toolButtons[EditorTool.Polygon] = PolygonToolButton;
        _toolButtons[EditorTool.CurvedPolygon] = CurvedPolygonToolButton;
        _toolButtons[EditorTool.Text] = TextToolButton;
        _toolButtons[EditorTool.Image] = ImageToolButton;
        _toolButtons[EditorTool.Pencil] = PencilToolButton;
        _toolButtons[EditorTool.Pan] = PanToolButton;

        foreach (var (tool, button) in _toolButtons)
        {
            if (TryCreateMoreShapeIcon(tool, out var icon))
            {
                button.Content = icon;
            }
        }
    }

    private void InitializeFillPresetColors()
    {
        BuildPresetColorGrid(FillPresetGrid, PresetFillColor_Click);
        BuildPresetColorGrid(StrokePresetGrid, PresetStrokeColor_Click);
        BuildPresetColorGrid(PencilPresetGrid, PresetPencilColor_Click);
        BuildPresetColorGrid(TextPresetGrid, PresetTextColor_Click);
    }

    private void BuildPresetColorGrid(Grid target, RoutedEventHandler handler)
    {
        for (var index = 0; index < FillColorPalette.All.Count; index++)
        {
            var option = FillColorPalette.All[index];
            var name = _resourceLoader.GetString(option.NameResourceKey);
            var button = new Button
            {
                Width = 32,
                Height = 32,
                Padding = new Thickness(6),
                Tag = option.Id,
                Content = new Border
                {
                    Width = 20,
                    Height = 20,
                    Background = new SolidColorBrush(option.Color),
                    CornerRadius = new CornerRadius(4),
                },
            };
            button.Click += handler;
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            Grid.SetRow(button, index / 5);
            Grid.SetColumn(button, index % 5);
            target.Children.Add(button);
        }
    }

    private void InitializeCanvasBackgroundColors()
    {
        for (var index = 0; index < CanvasBackgroundPalette.All.Count; index++)
        {
            var option = CanvasBackgroundPalette.All[index];
            var name = _resourceLoader.GetString(option.NameResourceKey);
            var button = new Button
            {
                Width = 38,
                Height = 38,
                Padding = new Thickness(6),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderBrush = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(6),
                Tag = option.Id,
                Content = CreateCanvasBackgroundSwatch(option),
            };
            button.Click += CanvasBackground_Click;
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            Grid.SetRow(button, index / 5);
            Grid.SetColumn(button, index % 5);
            _canvasBackgroundButtons[option.Id] = button;
            CanvasBackgroundGrid.Children.Add(button);
        }

        UpdateCanvasBackgroundSelection();
    }

    private static FrameworkElement CreateCanvasBackgroundSwatch(CanvasBackgroundPalette.Option option)
    {
        if (option.Color.A != 0)
        {
            return new Border
            {
                Width = 24,
                Height = 24,
                Background = new SolidColorBrush(option.Color),
                BorderBrush = new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
            };
        }

        var checker = new Canvas { Width = 24, Height = 24 };
        var light = new SolidColorBrush(CanvasBackgroundPalette.CheckerLightColor);
        var dark = new SolidColorBrush(CanvasBackgroundPalette.CheckerDarkColor);
        for (var row = 0; row < 2; row++)
        {
            for (var column = 0; column < 2; column++)
            {
                var square = new Rectangle
                {
                    Width = 12,
                    Height = 12,
                    Fill = (row + column) % 2 == 0 ? light : dark,
                };
                Canvas.SetLeft(square, column * 12);
                Canvas.SetTop(square, row * 12);
                checker.Children.Add(square);
            }
        }

        return new Border
        {
            Width = 24,
            Height = 24,
            Child = checker,
            BorderBrush = new SolidColorBrush(Color.FromArgb(64, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
        };
    }

    private void UpdateCanvasBackgroundSelection()
    {
        var selected = CanvasBackgroundPalette.Match(_viewModel.Document.Canvas.Background);
        var accent = new SolidColorBrush(AppThemePalette.Get(_themeColor).Color);
        foreach (var (id, button) in _canvasBackgroundButtons)
        {
            button.BorderBrush = selected?.Id == id
                ? accent
                : new SolidColorBrush(Colors.Transparent);
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }

        args.Cancel = true;
        _ = SaveDraftAndCloseAsync();
    }

    private async Task SaveDraftAndCloseAsync()
    {
        if (_isClosingForDraft)
        {
            return;
        }

        _isClosingForDraft = true;
        try
        {
            _autosaveTimer.Stop();
            await SaveDraftAsync(_viewModel.IsDirty);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Draft save on close failed");
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    private async Task SaveDraftAsync(bool isDirty)
    {
        await _autosaveGate.WaitAsync();
        try
        {
            await _autosave.SaveAsync(
                _viewModel.Document,
                _assets.Images,
                _viewModel.CurrentFilePath,
                isDirty);
        }
        finally
        {
            _autosaveGate.Release();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _uiSettings.ColorValuesChanged -= OnSystemColorValuesChanged;
        _autosaveTimer.Stop();

        var presenterState = (_appWindow.Presenter as OverlappedPresenter)?.State;
        if (presenterState == OverlappedPresenterState.Maximized)
        {
            _settings.Current.IsWindowMaximized = true;
        }
        else
        {
            _settings.Current.IsWindowMaximized = false;
            var size = _appWindow.Size;
            var position = _appWindow.Position;
            _settings.Current.WindowWidth = size.Width;
            _settings.Current.WindowHeight = size.Height;
            _settings.Current.WindowX = position.X;
            _settings.Current.WindowY = position.Y;
        }

        _settings.Current.PencilStroke = _pencilStroke;
        _settings.Current.PencilStrokeWidth = _pencilStrokeWidth;
        _settings.Current.PencilDash = _pencilDash;
        _settings.Save();
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        ApplyTheme();
        RenderAll();
        DispatcherQueue.TryEnqueue(() =>
        {
            FitToPage();
            FocusSink.Focus(FocusState.Programmatic);
        });

        _autosaveTimer.Start();
        if (!string.IsNullOrWhiteSpace(_startupFile))
        {
            var path = _startupFile;
            _startupFile = null;
            if (!await OpenPathAsync(path, confirm: false))
            {
                await TryLoadDraftAsync();
            }
        }
        else
        {
            await TryLoadDraftAsync();
        }
    }

    private ElementTheme CurrentDialogTheme => _themeMode switch
    {
        "Dark" => ElementTheme.Dark,
        "Light" => ElementTheme.Light,
        _ => ElementTheme.Default,
    };

    private void ApplyTheme()
    {
        var theme = CurrentDialogTheme;
        RootGrid.RequestedTheme = theme;
        FillColorPicker.RequestedTheme = theme;
        StrokeColorPicker.RequestedTheme = theme;
        TextColorPicker.RequestedTheme = theme;
        ApplyThemeColor();
        if (_canvasBackgroundButtons.Count > 0)
        {
            UpdateCanvasBackgroundSelection();
        }
    }

    private void ApplyThemeColor()
    {
        var resources = Application.Current.Resources;
        foreach (var key in AccentResourceKeys)
        {
            resources.Remove(key);
        }

        if (_accessibilitySettings.HighContrast)
        {
            return;
        }

        var color = AppThemePalette.Get(_themeColor).Color;
        var foreground = UsesDarkForeground(color) ? Colors.Black : Colors.White;
        foreach (var mergedDictionary in resources.MergedDictionaries)
        {
            if (mergedDictionary is not XamlControlsResources controlsResources)
            {
                continue;
            }

            UpdateAccentThemeDictionary(controlsResources.ThemeDictionaries["Default"] as ResourceDictionary, color, foreground, isLight: false);
            UpdateAccentThemeDictionary(controlsResources.ThemeDictionaries["Light"] as ResourceDictionary, color, foreground, isLight: true);
            break;
        }
    }

    private static void UpdateAccentThemeDictionary(ResourceDictionary? resources, Color color, Color foreground, bool isLight)
    {
        if (resources is null)
        {
            return;
        }

        var accentText = isLight ? Blend(color, Colors.Black, 0.2) : Blend(color, Colors.White, 0.35);
        SetBrushColor(resources, "SystemControlBackgroundAccentBrush", color);
        SetBrushColor(resources, "SystemControlHighlightListAccentVeryHighBrush", color);
        SetBrushColor(resources, "SystemControlHighlightListAccentMediumLowBrush", color);
        SetBrushColor(resources, "AccentFillColorSelectedTextBackgroundBrush", color);
        SetBrushColor(resources, "AccentFillColorDefaultBrush", color);
        SetBrushColor(resources, "AccentFillColorSecondaryBrush", color);
        SetBrushColor(resources, "AccentFillColorTertiaryBrush", color);
        SetBrushColor(resources, "AccentFillColorDisabledBrush", WithAlpha(color, 102));
        SetBrushColor(resources, "AccentTextFillColorPrimaryBrush", accentText);
        SetBrushColor(resources, "AccentTextFillColorSecondaryBrush", WithAlpha(accentText, 230));
        SetBrushColor(resources, "AccentTextFillColorTertiaryBrush", WithAlpha(accentText, 204));
        SetBrushColor(resources, "AccentTextFillColorDisabledBrush", WithAlpha(accentText, 102));
        SetBrushColor(resources, "TextOnAccentFillColorSelectedTextBrush", foreground);
        SetBrushColor(resources, "TextOnAccentFillColorPrimaryBrush", foreground);
        SetBrushColor(resources, "TextOnAccentFillColorSecondaryBrush", WithAlpha(foreground, 179));
        SetBrushColor(resources, "TextOnAccentFillColorDisabledBrush", WithAlpha(foreground, 128));
    }

    private static void SetBrushColor(ResourceDictionary resources, string key, Color color)
    {
        if (resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    private static Color Blend(Color source, Color target, double amount)
    {
        return Color.FromArgb(
            source.A,
            (byte)Math.Round(source.R + ((target.R - source.R) * amount)),
            (byte)Math.Round(source.G + ((target.G - source.G) * amount)),
            (byte)Math.Round(source.B + ((target.B - source.B) * amount)));
    }

    private static Color WithAlpha(Color color, byte alpha)
    {
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }

    private static bool UsesDarkForeground(Color color)
    {
        var luminance = ((0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B)) / 255;
        return luminance > 0.62;
    }

    private void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_themeMode == "System")
            {
                ApplyTheme();
            }
        });
    }

    // ---------------------------------------------------------------- rendering

    private void RenderAll()
    {
        if (!_isLoaded)
        {
            return;
        }

        var document = _viewModel.Document;
        UpdatePage(document);
        var layersById = new Dictionary<string, Layer>(document.Layers.Count, StringComparer.Ordinal);
        foreach (var layer in document.Layers)
        {
            layersById[layer.Id] = layer;
        }

        var liveIds = new HashSet<string>(StringComparer.Ordinal);
        var visualIndex = 0;
        foreach (var item in document.OrderedObjects())
        {
            liveIds.Add(item.Id);
            var visual = GetOrCreateVisual(item);
            UpdateVisual(visual, item);
            var layerVisible = !layersById.TryGetValue(item.LayerId, out var layer) || layer.IsVisible;
            visual.Visibility = item.IsVisible && layerVisible
                ? Visibility.Visible
                : Visibility.Collapsed;
            Canvas.SetZIndex(visual, visualIndex++);
        }

        foreach (var id in _visuals.Keys.Where(id => !liveIds.Contains(id)).ToList())
        {
            ObjectCanvas.Children.Remove(_visuals[id]);
            _visuals.Remove(id);
        }

        CanvasHint.Visibility = document.Objects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderOverlay();
        UpdateInspector();
        UpdateChrome();
    }

    private void UpdatePage(Document document)
    {
        var width = Math.Max(1, document.Canvas.Width);
        var height = Math.Max(1, document.Canvas.Height);
        SceneRoot.Width = width;
        SceneRoot.Height = height;

        PageShadow.Width = width;
        PageShadow.Height = height;
        Canvas.SetLeft(PageShadow, 7);
        Canvas.SetTop(PageShadow, 7);

        PageBackground.Width = width;
        PageBackground.Height = height;
        Canvas.SetLeft(PageBackground, 0);
        Canvas.SetTop(PageBackground, 0);
        PageBackground.Background = ColorHelper.Brush(document.Canvas.Background);

        ObjectCanvas.Width = width;
        ObjectCanvas.Height = height;
        _objectClip.Rect = new Rect(0, 0, width, height);
        if (!ReferenceEquals(ObjectCanvas.Clip, _objectClip))
        {
            ObjectCanvas.Clip = _objectClip;
        }

        UpdateGrid(width, height);
        UpdateCheckerboard(width, height);
    }

    private void UpdateCheckerboard(double width, double height)
    {
        if (ColorHelper.FromHex(_viewModel.Document.Canvas.Background).A != 0)
        {
            CheckerCanvas.Visibility = Visibility.Collapsed;
            return;
        }

        var needsRebuild =
            Math.Abs(CheckerCanvas.Width - width) > 0.5 ||
            Math.Abs(CheckerCanvas.Height - height) > 0.5;
        CheckerCanvas.Width = width;
        CheckerCanvas.Height = height;
        CheckerCanvas.Visibility = Visibility.Visible;
        if (!needsRebuild && CheckerCanvas.Children.Count > 0)
        {
            return;
        }

        CheckerCanvas.Children.Clear();
        const double Square = 40;
        var light = new SolidColorBrush(CanvasBackgroundPalette.CheckerLightColor);
        var dark = new SolidColorBrush(CanvasBackgroundPalette.CheckerDarkColor);
        CheckerCanvas.Children.Add(new Rectangle
        {
            Width = width,
            Height = height,
            Fill = light,
            IsHitTestVisible = false,
        });

        var darkGeometry = new PathGeometry();
        for (var y = 0.0; y < height; y += Square)
        {
            var yEnd = Math.Min(y + Square, height);
            var row = (int)(y / Square);
            for (var x = (row % 2 == 0 ? Square : 0.0); x < width; x += Square * 2)
            {
                var xEnd = Math.Min(x + Square, width);
                var figure = new PathFigure
                {
                    StartPoint = new Point(x, y),
                    IsClosed = true,
                    IsFilled = true,
                };
                figure.Segments.Add(new LineSegment { Point = new Point(xEnd, y) });
                figure.Segments.Add(new LineSegment { Point = new Point(xEnd, yEnd) });
                figure.Segments.Add(new LineSegment { Point = new Point(x, yEnd) });
                darkGeometry.Figures.Add(figure);
            }
        }

        CheckerCanvas.Children.Add(new XamlPath
        {
            Data = darkGeometry,
            Fill = dark,
            IsHitTestVisible = false,
        });
    }

    private void UpdateGrid(double width, double height)
    {
        var showGrid = _settings.Current.ShowGrid;
        if (_gridInitialized &&
            Math.Abs(_gridWidth - width) < 0.5 &&
            Math.Abs(_gridHeight - height) < 0.5 &&
            _gridShowGrid == showGrid)
        {
            return;
        }

        _gridInitialized = true;
        _gridWidth = width;
        _gridHeight = height;
        _gridShowGrid = showGrid;

        GridCanvas.Children.Clear();
        GridCanvas.Width = width;
        GridCanvas.Height = height;
        if (!showGrid)
        {
            return;
        }

        var minorGeometry = new PathGeometry();
        var majorGeometry = new PathGeometry();
        for (var x = GridSize; x < width; x += GridSize)
        {
            var isMajor = Math.Abs(x % MajorGridSize) < 0.001;
            var target = isMajor ? majorGeometry : minorGeometry;
            var figure = new PathFigure
            {
                StartPoint = new Point(x, 0),
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new LineSegment { Point = new Point(x, height) });
            target.Figures.Add(figure);
        }

        for (var y = GridSize; y < height; y += GridSize)
        {
            var isMajor = Math.Abs(y % MajorGridSize) < 0.001;
            var target = isMajor ? majorGeometry : minorGeometry;
            var figure = new PathFigure
            {
                StartPoint = new Point(0, y),
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new LineSegment { Point = new Point(width, y) });
            target.Figures.Add(figure);
        }

        if (minorGeometry.Figures.Count > 0)
        {
            GridCanvas.Children.Add(new XamlPath
            {
                Data = minorGeometry,
                Stroke = new SolidColorBrush(Color.FromArgb(26, 96, 96, 96)),
                StrokeThickness = 1,
                IsHitTestVisible = false,
            });
        }

        if (majorGeometry.Figures.Count > 0)
        {
            GridCanvas.Children.Add(new XamlPath
            {
                Data = majorGeometry,
                Stroke = new SolidColorBrush(Color.FromArgb(56, 96, 96, 96)),
                StrokeThickness = 1.2,
                IsHitTestVisible = false,
            });
        }
    }

    private FrameworkElement GetOrCreateVisual(SceneObject item)
    {
        if (_visuals.TryGetValue(item.Id, out var existing))
        {
            return existing;
        }

        FrameworkElement visual = item switch
        {
            ShapeObject shape => CreateShapeVisual(shape),
            TextObject => new TextBlock { TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false },
            ImageObject => new Image { Stretch = Stretch.Fill, IsHitTestVisible = false },
            PathObject => new XamlPath { IsHitTestVisible = false },
            PolygonObject => new XamlPath { IsHitTestVisible = false },
            _ => new Border { IsHitTestVisible = false },
        };

        visual.IsHitTestVisible = false;
        ObjectCanvas.Children.Add(visual);
        _visuals[item.Id] = visual;
        return visual;
    }

    private static FrameworkElement CreateShapeVisual(ShapeObject shape)
    {
        return shape.Kind switch
        {
            ShapeKind.Rectangle or ShapeKind.RoundedRectangle => new Rectangle { IsHitTestVisible = false },
            ShapeKind.Ellipse => new Ellipse { IsHitTestVisible = false },
            _ => new XamlPath { IsHitTestVisible = false },
        };
    }

    private static void UpdateVisualTransform(FrameworkElement visual, SceneObject item)
    {
        visual.RenderTransformOrigin = new Point(0, 0);
        visual.RenderTransform = new MatrixTransform { Matrix = ToXamlMatrix(item.Transform.ToMatrix()) };
    }

    private void UpdateVisual(FrameworkElement visual, SceneObject item)
    {
        visual.Opacity = Math.Clamp(item.Opacity, 0, 1);
        visual.Visibility = item.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        UpdateVisualTransform(visual, item);

        switch (item)
        {
            case ShapeObject shape when visual is Rectangle rectangle:
                UpdateRectangle(rectangle, shape);
                break;
            case ShapeObject shape when visual is Ellipse ellipse:
                UpdateEllipse(ellipse, shape);
                break;
            case ShapeObject shape when visual is XamlPath path:
                UpdateShapePath(path, shape);
                break;
            case TextObject text when visual is TextBlock textBlock:
                UpdateTextBlock(textBlock, text);
                break;
            case ImageObject image when visual is Image imageControl:
                UpdateImage(imageControl, image);
                break;
            case PathObject freehand when visual is XamlPath path:
                UpdateFreehandPath(path, freehand);
                break;
            case PolygonObject polygon when visual is XamlPath path:
                UpdatePolygonPath(path, polygon);
                break;
        }
    }

    private void UpdateRectangle(Rectangle rectangle, ShapeObject shape)
    {
        rectangle.Width = shape.Transform.Width;
        rectangle.Height = shape.Transform.Height;
        rectangle.RadiusX = shape.Kind == ShapeKind.RoundedRectangle ? shape.CornerRadius : 0;
        rectangle.RadiusY = rectangle.RadiusX;
        ApplyShapeStyle(rectangle, shape);
    }

    private void UpdateEllipse(Ellipse ellipse, ShapeObject shape)
    {
        ellipse.Width = shape.Transform.Width;
        ellipse.Height = shape.Transform.Height;
        ApplyShapeStyle(ellipse, shape);
    }

    private void ApplyShapeStyle(Shape shape, ShapeObject model)
    {
        shape.Fill = model.IsFilled ? ColorHelper.Brush(model.Fill) : null;
        shape.Stroke = model.IsStroked ? ColorHelper.Brush(model.Stroke) : null;
        shape.StrokeThickness = Math.Max(0, model.StrokeWidth);
        shape.StrokeDashArray = model.Dash switch
        {
            "dash" => new DoubleCollection { 4, 2 },
            "dot" => new DoubleCollection { 1, 1 },
            _ => null,
        };
        shape.StrokeStartLineCap = PenLineCap.Round;
        shape.StrokeEndLineCap = PenLineCap.Round;
        shape.StrokeLineJoin = PenLineJoin.Round;
        shape.StrokeDashCap = PenLineCap.Round;
    }

    private void UpdateShapePath(XamlPath path, ShapeObject shape)
    {
        path.Data = BuildShapeGeometry(shape);
        path.Fill = shape.IsFilled ? ColorHelper.Brush(shape.Fill) : null;
        path.Stroke = shape.IsStroked ? ColorHelper.Brush(shape.Stroke) : null;
        path.StrokeThickness = Math.Max(0, shape.StrokeWidth);
        path.StrokeDashArray = shape.Dash switch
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

    private void UpdateTextBlock(TextBlock block, TextObject model)
    {
        block.Width = model.Transform.Width;
        block.Height = model.Transform.Height;
        block.Text = model.Text;
        block.FontFamily = new FontFamily(model.FontFamily);
        block.FontSize = Math.Clamp(model.FontSize, 6, 300);
        block.FontWeight = ToFontWeight(GetEffectiveFontWeight(model));
        block.FontStyle = model.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
        block.TextDecorations = model.Underline ? Windows.UI.Text.TextDecorations.Underline : Windows.UI.Text.TextDecorations.None;
        block.Foreground = ColorHelper.Brush(model.Color);
        block.TextAlignment = model.Align switch
        {
            TextAlign.Center => TextAlignment.Center,
            TextAlign.Right => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
        block.TextWrapping = TextWrapping.Wrap;
        block.LineHeight = Math.Max(1, model.FontSize * model.LineSpacing);
        block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        block.VerticalAlignment = VerticalAlignment.Top;
        block.IsTextSelectionEnabled = false;
    }

    private static int GetEffectiveFontWeight(TextObject text)
    {
        return text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
    }

    private static int GetFontWeightIndex(int weight)
    {
        return weight switch
        {
            <= 300 => 0,
            <= 400 => 1,
            <= 600 => 2,
            <= 700 => 3,
            _ => 4,
        };
    }

    private static Windows.UI.Text.FontWeight ToFontWeight(int weight)
    {
        return weight switch
        {
            <= 300 => Microsoft.UI.Text.FontWeights.Light,
            <= 400 => Microsoft.UI.Text.FontWeights.Normal,
            <= 600 => Microsoft.UI.Text.FontWeights.SemiBold,
            <= 700 => Microsoft.UI.Text.FontWeights.Bold,
            _ => Microsoft.UI.Text.FontWeights.Black,
        };
    }

    private void UpdateImage(Image image, ImageObject model)
    {
        image.Width = model.Transform.Width;
        image.Height = model.Transform.Height;
        var asset = _assets.Find(model.AssetId);
        image.Source = asset?.Bitmap;
        image.Opacity = asset is null ? 0.25 : Math.Clamp(model.Opacity, 0, 1);
    }

    private void UpdateFreehandPath(XamlPath path, PathObject model)
    {
        path.Data = BuildFreehandGeometry(model);
        path.Fill = null;
        path.Stroke = ColorHelper.Brush(model.Stroke);
        path.StrokeThickness = Math.Max(0.5, model.StrokeWidth);
        path.StrokeStartLineCap = PenLineCap.Round;
        path.StrokeEndLineCap = PenLineCap.Round;
        path.StrokeLineJoin = PenLineJoin.Round;
        path.StrokeDashArray = model.Dash switch
        {
            "dash" => new DoubleCollection { 4, 2 },
            "dot" => new DoubleCollection { 1, 1 },
            _ => null,
        };
    }

    private static Geometry BuildShapeGeometry(ShapeObject shape)
    {
        var width = Math.Max(1, shape.Transform.Width);
        var height = Math.Max(1, shape.Transform.Height);
        var points = new List<Point>();

        switch (shape.Kind)
        {
            case ShapeKind.Triangle:
                points.Add(new Point(width / 2, 0));
                points.Add(new Point(width, height));
                points.Add(new Point(0, height));
                break;
            case ShapeKind.Diamond:
                points.Add(new Point(width / 2, 0));
                points.Add(new Point(width, height / 2));
                points.Add(new Point(width / 2, height));
                points.Add(new Point(0, height / 2));
                break;
            case ShapeKind.Pentagon:
                AddRegularPolygon(points, width, height, 5);
                break;
            case ShapeKind.Hexagon:
                AddRegularPolygon(points, width, height, 6);
                break;
            case ShapeKind.Star:
                AddStar(points, width, height, 5);
                break;
            case ShapeKind.Line:
                return BuildLineGeometry(width, height, arrow: false);
            case ShapeKind.Arrow:
                return BuildLineGeometry(width, height, arrow: true);
            case ShapeKind.SpeechBubble:
                points.Add(new Point(0, 0));
                points.Add(new Point(width, 0));
                points.Add(new Point(width, height * 0.78));
                points.Add(new Point(width * 0.42, height * 0.78));
                points.Add(new Point(width * 0.28, height));
                points.Add(new Point(width * 0.28, height * 0.78));
                points.Add(new Point(0, height * 0.78));
                break;
            default:
                points.Add(new Point(0, 0));
                points.Add(new Point(width, 0));
                points.Add(new Point(width, height));
                points.Add(new Point(0, height));
                break;
        }

        return CreatePolygonGeometry(points, closed: true);
    }

    private static Geometry BuildLineGeometry(double width, double height, bool arrow)
    {
        var figure = new PathFigure
        {
            StartPoint = new Point(0, 0),
            IsClosed = false,
            IsFilled = false,
        };
        figure.Segments.Add(new LineSegment { Point = new Point(width, height) });

        if (arrow)
        {
            var dx = width;
            var dy = height;
            var length = Math.Sqrt((dx * dx) + (dy * dy));
            if (length > 0.001)
            {
                var ux = dx / length;
                var uy = dy / length;
                var head = Math.Min(16, length * 0.35);
                var px = -uy;
                var py = ux;
                var tip = new Point(width, height);
                var left = new Point(
                    tip.X - (ux * head) + (px * head * 0.55),
                    tip.Y - (uy * head) + (py * head * 0.55));
                var right = new Point(
                    tip.X - (ux * head) - (px * head * 0.55),
                    tip.Y - (uy * head) - (py * head * 0.55));
                figure.Segments.Add(new LineSegment { Point = left });
                figure.Segments.Add(new LineSegment { Point = tip });
                figure.Segments.Add(new LineSegment { Point = right });
            }
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private static Geometry BuildFreehandGeometry(PathObject path)
    {
        var width = Math.Max(1, path.Transform.Width);
        var height = Math.Max(1, path.Transform.Height);
        if (path.Points.Count == 0)
        {
            return new PathGeometry();
        }

        var figure = new PathFigure
        {
            StartPoint = new Point(path.Points[0].X * width, path.Points[0].Y * height),
            IsClosed = false,
            IsFilled = false,
        };
        for (var i = 1; i < path.Points.Count; i++)
        {
            figure.Segments.Add(new LineSegment
            {
                Point = new Point(path.Points[i].X * width, path.Points[i].Y * height),
            });
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private static Geometry CreatePolygonGeometry(IReadOnlyList<Point> points, bool closed)
    {
        var geometry = new PathGeometry();
        if (points.Count == 0)
        {
            return geometry;
        }

        var figure = new PathFigure
        {
            StartPoint = points[0],
            IsClosed = closed,
            IsFilled = closed,
        };
        for (var i = 1; i < points.Count; i++)
        {
            figure.Segments.Add(new LineSegment { Point = points[i] });
        }

        geometry.Figures.Add(figure);
        return geometry;
    }

    private static void AddRegularPolygon(List<Point> points, double width, double height, int count)
    {
        var raw = new List<Point>(count);
        for (var i = 0; i < count; i++)
        {
            var angle = (-Math.PI / 2) + (i * 2 * Math.PI / count);
            raw.Add(new Point(Math.Cos(angle), Math.Sin(angle)));
        }

        AddNormalizedPoints(points, raw, width, height);
    }

    private static void AddStar(List<Point> points, double width, double height, int pointsCount)
    {
        var raw = new List<Point>(pointsCount * 2);
        for (var i = 0; i < pointsCount * 2; i++)
        {
            var angle = (-Math.PI / 2) + (i * Math.PI / pointsCount);
            var factor = i % 2 == 0 ? 1.0 : 0.42;
            raw.Add(new Point(factor * Math.Cos(angle), factor * Math.Sin(angle)));
        }

        AddNormalizedPoints(points, raw, width, height);
    }

    private static void AddNormalizedPoints(List<Point> target, List<Point> raw, double width, double height)
    {
        if (raw.Count == 0)
        {
            return;
        }

        var minX = raw[0].X;
        var maxX = raw[0].X;
        var minY = raw[0].Y;
        var maxY = raw[0].Y;
        for (var i = 1; i < raw.Count; i++)
        {
            minX = Math.Min(minX, raw[i].X);
            maxX = Math.Max(maxX, raw[i].X);
            minY = Math.Min(minY, raw[i].Y);
            maxY = Math.Max(maxY, raw[i].Y);
        }

        var spanX = Math.Max(1e-6, maxX - minX);
        var spanY = Math.Max(1e-6, maxY - minY);
        foreach (var point in raw)
        {
            target.Add(new Point(
                (point.X - minX) / spanX * width,
                (point.Y - minY) / spanY * height));
        }
    }

    private static Microsoft.UI.Xaml.Media.Matrix ToXamlMatrix(Matrix3x2 matrix)
    {
        return new Microsoft.UI.Xaml.Media.Matrix(
            matrix.M11,
            matrix.M12,
            matrix.M21,
            matrix.M22,
            matrix.M31,
            matrix.M32);
    }

    // ---------------------------------------------------------------- view and overlay

    private Matrix3x2 ViewMatrix => Matrix3x2.CreateScale((float)_zoom) * Matrix3x2.CreateTranslation(_pan.X, _pan.Y);

    private PointD ScreenToWorld(Point point)
    {
        if (!Matrix3x2.Invert(ViewMatrix, out var inverse))
        {
            return new PointD(0, 0);
        }

        var result = Vector2.Transform(new Vector2((float)point.X, (float)point.Y), inverse);
        return new PointD(result.X, result.Y);
    }

    private Point WorldToScreen(PointD point)
    {
        var result = Vector2.Transform(new Vector2((float)point.X, (float)point.Y), ViewMatrix);
        return new Point(result.X, result.Y);
    }

    private void ApplyView()
    {
        ConstrainPan();
        SceneRoot.RenderTransformOrigin = new Point(0, 0);
        SceneRoot.RenderTransform = new MatrixTransform { Matrix = ToXamlMatrix(ViewMatrix) };

        var canvas = _viewModel.Document.Canvas;
        _previewClip.Rect = new Rect(
            _pan.X,
            _pan.Y,
            Math.Max(1, canvas.Width * _zoom),
            Math.Max(1, canvas.Height * _zoom));
        if (!ReferenceEquals(PreviewCanvas.Clip, _previewClip))
        {
            PreviewCanvas.Clip = _previewClip;
        }
        _isApplyingZoom = true;
        ZoomSlider.Value = Math.Clamp(_zoom * 100, ZoomSlider.Minimum, ZoomSlider.Maximum);
        _isApplyingZoom = false;
        ZoomText.Text = $"{_zoom * 100:0}%";
        RenderOverlay();
        UpdateChrome();
    }

    private void ConstrainPan()
    {
        if (CanvasHost.ActualWidth <= 0 || CanvasHost.ActualHeight <= 0)
        {
            return;
        }

        var canvas = _viewModel.Document.Canvas;
        var scaledWidth = Math.Max(1, canvas.Width * _zoom);
        var scaledHeight = Math.Max(1, canvas.Height * _zoom);
        var visibleWidth = Math.Min(MinimumVisiblePage, scaledWidth);
        var visibleHeight = Math.Min(MinimumVisiblePage, scaledHeight);
        _pan.X = (float)Math.Clamp(
            _pan.X,
            visibleWidth - scaledWidth,
            CanvasHost.ActualWidth - visibleWidth);
        _pan.Y = (float)Math.Clamp(
            _pan.Y,
            visibleHeight - scaledHeight,
            CanvasHost.ActualHeight - visibleHeight);
    }

    private void FitToPage()
    {
        if (CanvasHost.ActualWidth < 20 || CanvasHost.ActualHeight < 20)
        {
            return;
        }

        var document = _viewModel.Document;
        var availableWidth = Math.Max(40, CanvasHost.ActualWidth - 100);
        var availableHeight = Math.Max(40, CanvasHost.ActualHeight - 100);
        _zoom = Math.Clamp(
            Math.Min(availableWidth / Math.Max(1, document.Canvas.Width), availableHeight / Math.Max(1, document.Canvas.Height)),
            0.1,
            2.0);
        _pan = new Vector2(
            (float)((CanvasHost.ActualWidth - (document.Canvas.Width * _zoom)) / 2),
            (float)((CanvasHost.ActualHeight - (document.Canvas.Height * _zoom)) / 2));
        _hasFitted = true;
        ApplyView();
    }

    private void RenderOverlay()
    {
        EnsureEditingPolygonStillValid();

        if (_isDrawingPolygon)
        {
            OverlayCanvas.Children.Clear();
            RenderPolygonDraftOverlay();
            return;
        }

        if (_editingPolygon is not null)
        {
            OverlayCanvas.Children.Clear();
            RenderPolygonEditOverlay(_editingPolygon);
            return;
        }

        var selection = _viewModel.Selection;
        if (selection.Count == 0)
        {
            _overlayRenderer.Hide(OverlayCanvas);
            HideSelectionActions();
            return;
        }

        if (selection.Count > 1)
        {
            var bounds = _viewModel.GetSelectionBounds();
            _overlayRenderer.RenderMultiSelection(
                OverlayCanvas,
                selection,
                bounds,
                WorldToScreen,
                GetGroupHandleScreenPoints(bounds),
                GetGroupRotationHandleScreenPoints(bounds),
                _hoveredHandleIndex,
                _moveEdgeSnapPreview,
                showMemberOutlines: !GroupService.IsSingleGroup(selection));
            PositionSelectionActions();
            return;
        }

        var selected = selection[0];
        var selectedLayer = _viewModel.Document.FindLayer(selected.LayerId);
        if (selected.IsLocked || !selected.IsVisible || selectedLayer is null || selectedLayer.IsLocked || !selectedLayer.IsVisible)
        {
            _overlayRenderer.Hide(OverlayCanvas);
            HideSelectionActions();
            return;
        }

        _overlayRenderer.RenderSingleSelection(
            OverlayCanvas,
            selected,
            WorldToScreen,
            GetHandleScreenPoints(selected),
            GetRotationHandleScreenPoints(selected),
            _hoveredHandleIndex,
            _moveEdgeSnapPreview);
        PositionSelectionActions();
    }

    private void RenderEdgeSnapMarker(PointD world)
    {
        var screen = WorldToScreen(world);
        var brush = ColorHelper.Brush("#FFF08000");
        var ring = new Ellipse
        {
            Width = 16,
            Height = 16,
            Fill = ColorHelper.Brush("#30F08000"),
            Stroke = brush,
            StrokeThickness = 2,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(ring, screen.X - 8);
        Canvas.SetTop(ring, screen.Y - 8);
        OverlayCanvas.Children.Add(ring);

        var dot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = brush,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(dot, screen.X - 3);
        Canvas.SetTop(dot, screen.Y - 3);
        OverlayCanvas.Children.Add(dot);
    }

    private static InputSystemCursorShape GetHandleCursor(int handle)
    {
        return handle switch
        {
            0 or 4 => InputSystemCursorShape.SizeNorthwestSoutheast,
            2 or 6 => InputSystemCursorShape.SizeNortheastSouthwest,
            1 or 5 => InputSystemCursorShape.SizeNorthSouth,
            3 or 7 => InputSystemCursorShape.SizeWestEast,
            8 => InputSystemCursorShape.SizeAll,
            _ => InputSystemCursorShape.Arrow,
        };
    }

    private void PositionSelectionActions()
    {
        if (!_viewModel.HasSelection || _dragMode != DragMode.None || _isPanning)
        {
            HideSelectionActions();
            return;
        }

        var multi = _viewModel.Selection.Count > 1;
        ActionRotateButton.Visibility = Visibility.Visible;
        ActionFlipHorizontalButton.Visibility = Visibility.Visible;
        ActionFlipVerticalButton.Visibility = Visibility.Visible;

        var bounds = _viewModel.GetSelectionBounds();
        var topLeft = WorldToScreen(new PointD(bounds.X, bounds.Y));
        var topRight = WorldToScreen(new PointD(bounds.Right, bounds.Y));
        var bottomLeft = WorldToScreen(new PointD(bounds.X, bounds.Bottom));

        SelectionActions.Visibility = Visibility.Visible;
        var scale = RootGrid.XamlRoot?.RasterizationScale ?? 1;
        if (!_selectionActionsMeasured ||
            _selectionActionsMulti != multi ||
            Math.Abs(_selectionActionsScale - scale) > 0.001)
        {
            SelectionActions.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _selectionActionsSize = SelectionActions.DesiredSize;
            _selectionActionsMulti = multi;
            _selectionActionsScale = scale;
            _selectionActionsMeasured = true;
        }

        var size = _selectionActionsSize;
        var centerX = (topLeft.X + topRight.X) / 2;
        var left = Math.Clamp(
            centerX - (size.Width / 2),
            8,
            Math.Max(8, CanvasHost.ActualWidth - size.Width - 8));
        var top = bottomLeft.Y + 12;
        if (top + size.Height > CanvasHost.ActualHeight - 8)
        {
            top = Math.Max(8, topLeft.Y - size.Height - 12);
        }

        Canvas.SetLeft(SelectionActions, left);
        Canvas.SetTop(SelectionActions, top);
    }

    private void HideSelectionActions()
    {
        SelectionActions.Visibility = Visibility.Collapsed;
    }

    private Point[] GetHandleScreenPoints(SceneObject item)
    {
        var transform = item.Transform;
        var local = new[]
        {
            new PointD(0, 0),
            new PointD(transform.Width / 2, 0),
            new PointD(transform.Width, 0),
            new PointD(transform.Width, transform.Height / 2),
            new PointD(transform.Width, transform.Height),
            new PointD(transform.Width / 2, transform.Height),
            new PointD(0, transform.Height),
            new PointD(0, transform.Height / 2),
        };

        return local.Select(point => WorldToScreen(transform.LocalToWorld(point))).ToArray();
    }

    private (Point Anchor, Point Handle)? GetRotationHandleScreenPoints(SceneObject item)
    {
        var transform = item.Transform;
        var offset = 24 / Math.Max(0.1, _zoom);
        var anchorY = transform.FlipV ? transform.Height : 0;
        var handleY = transform.FlipV ? transform.Height + offset : -offset;
        var anchor = WorldToScreen(transform.LocalToWorld(new PointD(transform.Width / 2, anchorY)));
        var handle = WorldToScreen(transform.LocalToWorld(new PointD(transform.Width / 2, handleY)));
        return (anchor, handle);
    }

    private int HitTestHandle(SceneObject item, Point screenPoint)
    {
        if (item.IsLocked)
        {
            return -1;
        }

        var handles = GetHandleScreenPoints(item);
        for (var i = 0; i < handles.Length; i++)
        {
            if (Distance(handles[i], screenPoint) <= HandleRadius)
            {
                return i;
            }
        }

        var rotate = GetRotationHandleScreenPoints(item);
        if (rotate is not null && Distance(rotate.Value.Handle, screenPoint) <= HandleRadius + 3)
        {
            return 8;
        }

        return -1;
    }

    private Point[] GetGroupHandleScreenPoints(RectD bounds)
    {
        var local = new[]
        {
            new PointD(bounds.X, bounds.Y),
            new PointD(bounds.CenterX, bounds.Y),
            new PointD(bounds.Right, bounds.Y),
            new PointD(bounds.Right, bounds.CenterY),
            new PointD(bounds.Right, bounds.Bottom),
            new PointD(bounds.CenterX, bounds.Bottom),
            new PointD(bounds.X, bounds.Bottom),
            new PointD(bounds.X, bounds.CenterY),
        };

        return local.Select(WorldToScreen).ToArray();
    }

    private (Point Anchor, Point Handle) GetGroupRotationHandleScreenPoints(RectD bounds)
    {
        var offset = 24 / Math.Max(0.1, _zoom);
        var anchor = WorldToScreen(new PointD(bounds.CenterX, bounds.Y));
        var handle = WorldToScreen(new PointD(bounds.CenterX, bounds.Y - offset));
        return (anchor, handle);
    }

    private int HitTestGroupHandle(RectD bounds, Point screenPoint)
    {
        var handles = GetGroupHandleScreenPoints(bounds);
        for (var i = 0; i < handles.Length; i++)
        {
            if (Distance(handles[i], screenPoint) <= HandleRadius)
            {
                return i;
            }
        }

        var rotate = GetGroupRotationHandleScreenPoints(bounds);
        if (Distance(rotate.Handle, screenPoint) <= HandleRadius + 3)
        {
            return 8;
        }

        return -1;
    }

    private static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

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

        if (_visuals.TryGetValue(_dragObject.Id, out var visual))
        {
            UpdateVisual(visual, _dragObject);
        }

        _gestureChanged = true;
        RenderOverlay();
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
            var geometry = new PathGeometry();
            var figure = new PathFigure
            {
                StartPoint = new Point(_dragStartScreen.X, _dragStartScreen.Y),
                IsClosed = false,
                IsFilled = false,
            };
            figure.Segments.Add(new LineSegment { Point = new Point(screenPoint.X, screenPoint.Y) });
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

        if (IsKeyDown(VirtualKey.Shift) && kind is not (ShapeKind.Line or ShapeKind.Arrow))
        {
            width = Math.Max(width, height);
            height = width;
        }

        var isLine = kind is ShapeKind.Line or ShapeKind.Arrow;
        var style = GetShapeStyle(kind);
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
            Transform = new ObjectTransform
            {
                CenterX = centerX,
                CenterY = centerY,
                Width = Math.Max(MinObjectSize, width),
                Height = Math.Max(MinObjectSize, height),
                FlipH = isLine && worldPoint.X < start.X,
                FlipV = isLine && worldPoint.Y < start.Y,
            },
        };

        _viewModel.PushUndo();
        _viewModel.AddObject(shape);
        _dragMode = DragMode.None;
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
                Height = 90,
            },
        };
        ApplyTextStyle(text);

        if (!await EditTextAsync(text, commitUndo: false))
        {
            return;
        }

        _viewModel.PushUndo();
        _viewModel.AddObject(text);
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
                        ? $"已選取「{GroupService.GetGroupDisplayName(_viewModel.Document, singleGroupId)}」（含 {summary.Count} 個物件），修改樣式將套用至群組內相容物件。"
                        : $"已選取 {summary.Count} 個物件，以下顯示共用屬性，修改會同時套用至全部選取物件。";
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
                    ShapeToggleRow.Visibility = summary.HasCommonStrokeToggle ? Visibility.Visible : Visibility.Collapsed;
                    FillEnabledToggle.Visibility = summary.HasCommonFill ? Visibility.Visible : Visibility.Collapsed;
                    StrokeEnabledToggle.Visibility = summary.HasCommonStrokeToggle ? Visibility.Visible : Visibility.Collapsed;
                    StrokeWidthBox.Minimum = summary.HasCommonStrokeToggle ? 0 : 1;

                    if (summary.HasCommonFill)
                    {
                        FillColorPicker.Color = ColorHelper.FromHex(summary.Fill.Value);
                        FillSwatch.Background = CreateColorSwatchBrush(summary.Fill);
                        FillEnabledToggle.IsChecked = ToToggleState(summary.IsFilled);
                        FillColorButton.IsEnabled = summary.AnyFilled;
                        FillSwatch.Opacity = summary.AnyFilled ? 1 : 0.35;
                    }

                    StrokeColorPicker.Color = ColorHelper.FromHex(summary.Stroke.Value);
                    StrokeSwatch.Background = CreateColorSwatchBrush(summary.Stroke);
                    StrokeEnabledToggle.IsChecked = ToToggleState(summary.IsStroked);
                    StrokeColorButton.IsEnabled = summary.AnyStroked;
                    StrokeSwatch.Opacity = summary.AnyStroked ? 1 : 0.35;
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
                    PencilColorPicker.Color = ColorHelper.FromHex(summary.Stroke.Value);
                    PencilSwatch.Background = CreateColorSwatchBrush(summary.Stroke);
                    SetNumericField(PencilWidthBox, summary.StrokeWidth);
                    SetDashCombo(PencilDashCombo, summary.Dash);
                }

                if (summary.HasCommonText)
                {
                    var addedFont = false;
                    foreach (var textItem in selection.OfType<TextObject>())
                    {
                        if (!_fonts.Contains(textItem.FontFamily, StringComparer.OrdinalIgnoreCase))
                        {
                            _fonts.Add(textItem.FontFamily);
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
                            font => string.Equals(font, summary.FontFamily.Value, StringComparison.OrdinalIgnoreCase));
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

                    TextColorPicker.Color = ColorHelper.FromHex(summary.TextColor.Value);
                    TextSwatch.Background = CreateColorSwatchBrush(summary.TextColor);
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

    private void FlipHorizontal_Click(object sender, RoutedEventArgs e)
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
            var pivotX = _viewModel.GetSelectionBounds().CenterX;
            brokeJoints = BreakExternalSelectionJoints();
            brokeExternalOnly = true;
            foreach (var item in _viewModel.Selection)
            {
                item.Transform.FlipHorizontalAround(pivotX);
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
            item.Transform.FlipHorizontalAround(item.Transform.CenterX);
        }

        if (brokeJoints)
        {
            _viewModel.SetStatus(brokeExternalOnly ? "翻轉群組時已解除外部共用點" : "翻轉圖形時已解除共用點");
        }

        _viewModel.MarkDirty();
    }

    private void FlipVertical_Click(object sender, RoutedEventArgs e)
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
            var pivotY = _viewModel.GetSelectionBounds().CenterY;
            brokeJoints = BreakExternalSelectionJoints();
            brokeExternalOnly = true;
            foreach (var item in _viewModel.Selection)
            {
                item.Transform.FlipVerticalAround(pivotY);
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
            item.Transform.FlipVerticalAround(item.Transform.CenterY);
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

    private void InspectorToggle_Click(object sender, RoutedEventArgs e)
    {
        SetInspectorVisible(InspectorToggle.IsChecked == true);
    }

    private void SetInspectorVisible(bool visible)
    {
        InspectorToggle.IsChecked = visible;
        InspectorColumn.Width = new GridLength(visible ? 320 : 0);
        InspectorPanelHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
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
        text.FontSize = Math.Clamp(style.FontSize, 8, 200);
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

    private void FillColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isApplyingInspector || DateTime.UtcNow < _colorGuardUntil || !_viewModel.HasSelection)
        {
            return;
        }

        ApplySelectionFillColor(args.NewColor);
    }

    private void PresetFillColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } ||
            FillColorPalette.Get(id) is not { } option ||
            !_viewModel.HasSelection)
        {
            return;
        }

        _isApplyingInspector = true;
        FillColorPicker.Color = option.Color;
        _isApplyingInspector = false;
        ApplySelectionFillColor(option.Color);
    }

    private void CloseFillColorFlyout_Click(object sender, RoutedEventArgs e)
    {
        FillColorFlyout.Hide();
    }

    private void ApplySelectionFillColor(Color color)
    {
        var fill = ColorHelper.ToHex(color);
        var isFilled = color.A > 0;
        if (!SelectionPropertyService.ApplyFillColor(_viewModel.Selection, fill, isFilled, () => _viewModel.PushUndo("fill")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        FillSwatch.Background = new SolidColorBrush(color);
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

    private void StrokeColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isApplyingInspector || DateTime.UtcNow < _colorGuardUntil || !_viewModel.HasSelection)
        {
            return;
        }

        ApplySelectionStrokeColor(args.NewColor);
    }

    private void PresetStrokeColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } ||
            FillColorPalette.Get(id) is not { } option ||
            !_viewModel.HasSelection)
        {
            return;
        }

        _isApplyingInspector = true;
        StrokeColorPicker.Color = option.Color;
        _isApplyingInspector = false;
        ApplySelectionStrokeColor(option.Color);
    }

    private void CloseStrokeColorFlyout_Click(object sender, RoutedEventArgs e)
    {
        StrokeColorFlyout.Hide();
    }

    private void ApplySelectionStrokeColor(Color color)
    {
        var stroke = ColorHelper.ToHex(color);
        var hasAlpha = color.A > 0;
        if (!SelectionPropertyService.ApplyStrokeColor(_viewModel.Selection, stroke, hasAlpha, () => _viewModel.PushUndo("stroke")))
        {
            return;
        }

        SaveSelectionShapeStyles();
        StrokeSwatch.Background = new SolidColorBrush(color);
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

    private void PencilColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isApplyingInspector || DateTime.UtcNow < _colorGuardUntil || !_viewModel.HasSelection)
        {
            return;
        }

        ApplySelectionPencilColor(args.NewColor);
    }

    private void PresetPencilColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } ||
            FillColorPalette.Get(id) is not { } option ||
            !_viewModel.HasSelection)
        {
            return;
        }

        _isApplyingInspector = true;
        PencilColorPicker.Color = option.Color;
        _isApplyingInspector = false;
        ApplySelectionPencilColor(option.Color);
    }

    private void ClosePencilColorFlyout_Click(object sender, RoutedEventArgs e)
    {
        PencilColorFlyout.Hide();
    }

    private void ApplySelectionPencilColor(Color color)
    {
        var stroke = ColorHelper.ToHex(color);
        if (!SelectionPropertyService.ApplyStrokeColor(_viewModel.Selection, stroke, color.A > 0, () => _viewModel.PushUndo("pencilStroke")))
        {
            return;
        }

        _pencilStroke = stroke;
        PencilSwatch.Background = new SolidColorBrush(color);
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
        if (_isApplyingInspector || !_viewModel.HasSelection || FontFamilyCombo.SelectedItem is not string font)
        {
            return;
        }

        if (!SelectionPropertyService.ApplyFontFamily(_viewModel.Selection, font, () => _viewModel.PushUndo()))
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

    private void TextColorPicker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isApplyingInspector || DateTime.UtcNow < _colorGuardUntil || !_viewModel.HasSelection)
        {
            return;
        }

        ApplySelectionTextColor(args.NewColor);
    }

    private void PresetTextColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } ||
            FillColorPalette.Get(id) is not { } option ||
            !_viewModel.HasSelection)
        {
            return;
        }

        _isApplyingInspector = true;
        TextColorPicker.Color = option.Color;
        _isApplyingInspector = false;
        ApplySelectionTextColor(option.Color);
    }

    private void CloseTextColorFlyout_Click(object sender, RoutedEventArgs e)
    {
        TextColorFlyout.Hide();
    }

    private void ApplySelectionTextColor(Color color)
    {
        var value = ColorHelper.ToHex(color);
        if (!SelectionPropertyService.ApplyTextColor(_viewModel.Selection, value, () => _viewModel.PushUndo("textColor")))
        {
            return;
        }

        TextSwatch.Background = new SolidColorBrush(color);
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

    private void ZoomSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isApplyingZoom)
        {
            return;
        }

        SetZoomAtCenter(e.NewValue / 100);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        SetZoomAtCenter(_zoom * 1.25);
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        SetZoomAtCenter(_zoom / 1.25);
    }

    private void Zoom100_Click(object sender, RoutedEventArgs e)
    {
        SetZoomAtCenter(1.0);
    }

    private void SetZoomAtCenter(double zoom)
    {
        var center = new Point(CanvasHost.ActualWidth / 2, CanvasHost.ActualHeight / 2);
        var world = ScreenToWorld(center);
        _zoom = Math.Clamp(zoom, 0.1, 8);
        var after = WorldToScreen(world);
        _pan += new Vector2(
            (float)(center.X - after.X),
            (float)(center.Y - after.Y));
        ApplyView();
    }

    private void FitButton_Click(object sender, RoutedEventArgs e)
    {
        FitToPage();
    }

    // ---------------------------------------------------------------- toolbar and commands

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string tag)
        {
            return;
        }

        if (!Enum.TryParse<EditorTool>(tag, out var tool))
        {
            return;
        }

        if (tool == EditorTool.Image)
        {
            SetTool(_tool);
            MoreShapesFlyout.Hide();
            RequestInsertImage();
            return;
        }

        SetTool(tool);
        MoreShapesFlyout.Hide();
    }

    private void MoreShapesButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button)
        {
            return;
        }

        button.IsChecked = IsMoreShapeTool(_tool);
        if (MoreShapesFlyout.IsOpen)
        {
            MoreShapesFlyout.Hide();
            return;
        }

        FlyoutBase.ShowAttachedFlyout(button);
    }

    private void SetTool(EditorTool tool)
    {
        if (_tool != tool)
        {
            CancelPolygonDraft();
            if (tool != EditorTool.Select)
            {
                ExitPolygonEditMode();
            }
        }

        _tool = tool;
        foreach (var (buttonTool, button) in _toolButtons)
        {
            button.IsChecked = buttonTool == tool;
        }

        MoreShapesButton.IsChecked = IsMoreShapeTool(tool);
        UpdateMoreShapesIcon();
        UpdateCursor();
    }

    private static bool IsMoreShapeTool(EditorTool tool)
    {
        return MoreShapeIconTemplates.ContainsKey(tool);
    }

    private void UpdateMoreShapesIcon()
    {
        MoreShapesButton.Content = TryCreateMoreShapeIcon(_tool, out var icon)
            ? icon
            : new FontIcon { Glyph = MoreShapesGlyph };
    }

    private bool TryCreateMoreShapeIcon(EditorTool tool, out FrameworkElement icon)
    {
        if (MoreShapeIconTemplates.TryGetValue(tool, out var templateKey) &&
            RootGrid.Resources.TryGetValue(templateKey, out var resource) &&
            resource is DataTemplate template &&
            template.LoadContent() is FrameworkElement content)
        {
            icon = content;
            return true;
        }

        icon = null!;
        return false;
    }

    private void RequestInsertImage()
    {
        if (_isPickingImage || !CanCreateOnCurrentLayer())
        {
            return;
        }

        var canvas = _viewModel.Document.Canvas;
        var center = new PointD(canvas.Width / 2, canvas.Height / 2);
        DispatcherQueue.TryEnqueue(() => _ = PickImageAtAsync(center));
    }

    private async Task PickImageAtAsync(PointD center)
    {
        if (_isPickingImage)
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
            await AddImageObjectAsync(bytes, IOPath.GetExtension(path), center);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Insert image failed");
            await ShowMessageAsync("插入圖片失敗", exception.Message);
        }
        finally
        {
            _isPickingImage = false;
        }
    }

    private async Task AddImageObjectAsync(byte[] bytes, string extension, PointD center)
    {
        if (!CanCreateOnCurrentLayer())
        {
            return;
        }

        var info = await _assets.AddAsync(bytes, extension);
        _viewModel.PushUndo();
        _viewModel.Document.AddAsset(info);

        var page = _viewModel.Document.Canvas;
        var maxWidth = page.Width * 0.55;
        var maxHeight = page.Height * 0.55;
        var scale = Math.Min(1, Math.Min(maxWidth / Math.Max(1, info.Width), maxHeight / Math.Max(1, info.Height)));
        var image = new ImageObject
        {
            AssetId = info.Id,
            Transform = new ObjectTransform
            {
                CenterX = center.X,
                CenterY = center.Y,
                Width = Math.Max(1, info.Width * scale),
                Height = Math.Max(1, info.Height * scale),
            },
        };
        _viewModel.AddObject(image);
    }

    private async Task<string?> PickImageFilePathAsync()
    {
        var picker = new PlatformFileOpenPicker(_appWindow.Id)
        {
            Title = "插入圖片",
            CommitButtonText = "插入",
        };

        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrWhiteSpace(pictures) && Directory.Exists(pictures))
        {
            picker.SuggestedStartFolder = pictures;
        }

        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".bmp");
        picker.FileTypeFilter.Add(".gif");
        var result = await picker.PickSingleFileAsync();
        return result?.Path;
    }

    private static bool IsImageExtension(string extension)
    {
        return extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif";
    }

    private static async Task<byte[]> ReadStorageFileBytesAsync(StorageFile file)
    {
        var buffer = await FileIO.ReadBufferAsync(file);
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }

    private async void NewButton_Click(object sender, RoutedEventArgs e)
    {
        await NewDocumentAsync();
    }

    private async Task NewDocumentAsync()
    {
        if (!await ConfirmSaveAsync())
        {
            return;
        }

        _viewModel.NewDocument();
        _assets.Clear();
        _autosave.Delete();
        AutosaveText.Text = string.Empty;
        HideDeleteToast();
        _hasFitted = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            RenderAll();
            FitToPage();
        });
    }

    private async void OpenMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await PickAndOpenAsync();
    }

    private async Task PickAndOpenAsync()
    {
        try
        {
            var picker = new PlatformFileOpenPicker(_appWindow.Id)
            {
                Title = "開啟檔案",
                CommitButtonText = "開啟",
            };

            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (!string.IsNullOrWhiteSpace(documents) && Directory.Exists(documents))
            {
                picker.SuggestedStartFolder = documents;
            }

            picker.FileTypeFilter.Add(FileAssociationService.Extension);
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                await OpenPathAsync(file.Path, confirm: true);
            }
        }
        catch (Exception exception)
        {
            await ShowMessageAsync("開啟失敗", exception.Message);
        }
    }

    private void BuildRecentFilesMenu()
    {
        if (RecentFilesMenu is null)
        {
            return;
        }

        RecentFilesMenu.Items.Clear();
        var recent = _settings.Current.RecentFiles;
        if (recent.Count == 0)
        {
            RecentFilesMenu.Items.Add(new MenuFlyoutItem
            {
                Text = "尚無最近開啟的檔案",
                IsEnabled = false,
            });
            return;
        }

        foreach (var path in recent)
        {
            var exists = File.Exists(path);
            var item = new MenuFlyoutItem
            {
                Text = exists
                    ? IOPath.GetFileName(path)
                    : $"{IOPath.GetFileName(path)}（找不到）",
                Tag = path,
                IsEnabled = exists,
            };
            ToolTipService.SetToolTip(item, path);
            item.Click += RecentFile_Click;
            RecentFilesMenu.Items.Add(item);
        }

        RecentFilesMenu.Items.Add(new MenuFlyoutSeparator());
        var clearItem = new MenuFlyoutItem { Text = "清除最近紀錄" };
        clearItem.Click += ClearRecentFiles_Click;
        RecentFilesMenu.Items.Add(clearItem);
    }

    private async void RecentFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string path })
        {
            await OpenPathAsync(path, confirm: true);
        }
    }

    private void ClearRecentFiles_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.RecentFiles.Clear();
        _settings.Save();
        BuildRecentFilesMenu();
    }

    private async Task<bool> OpenPathAsync(string path, bool confirm, bool addToRecent = true)
    {
        if (confirm && !await ConfirmSaveAsync())
        {
            return false;
        }

        try
        {
            var (document, assetBytes) = await _fileService.OpenAsync(path);
            foreach (var asset in document.Assets)
            {
                if (assetBytes.TryGetValue(asset.Id, out var bytes))
                {
                    await _assets.LoadAsync(asset, bytes);
                }
            }

            _assets.PruneUnused(document.Assets.Select(asset => asset.Id));

            _viewModel.SetDocument(document, path, resetHistory: true);
            if (addToRecent)
            {
                _settings.AddRecentFile(path);
                BuildRecentFilesMenu();
            }

            _autosave.Delete();
            _hasFitted = false;
            AutosaveText.Text = string.Empty;
            HideDeleteToast();
            DispatcherQueue.TryEnqueue(() =>
            {
                RenderAll();
                FitToPage();
            });
            _viewModel.SetStatus($"已開啟 {IOPath.GetFileName(path)}");
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Open failed");
            await ShowMessageAsync("無法開啟檔案", exception.Message);
            return false;
        }
    }

    private async Task<bool> TryLoadDraftAsync()
    {
        if (!_autosave.HasRecoverable)
        {
            return false;
        }

        var info = _autosave.LoadInfo();
        if (info is null)
        {
            return false;
        }

        try
        {
            var (document, assetBytes) = await _fileService.OpenAsync(_autosave.DocumentPath);
            foreach (var asset in document.Assets)
            {
                if (assetBytes.TryGetValue(asset.Id, out var bytes))
                {
                    await _assets.LoadAsync(asset, bytes);
                }
            }

            _assets.PruneUnused(document.Assets.Select(asset => asset.Id));

            var originalPath = !string.IsNullOrWhiteSpace(info.OriginalPath) && File.Exists(info.OriginalPath)
                ? info.OriginalPath
                : null;
            _viewModel.SetDocument(document, originalPath, resetHistory: true);
            _viewModel.IsDirty = info.IsDirty ?? true;
            _lastAutosavedVersion = _viewModel.ChangeVersion;
            _hasFitted = false;
            AutosaveText.Text = $"已載入上次草稿 {info.SavedAt:HH:mm}";
            HideDeleteToast();
            _viewModel.SetStatus("已載入上次草稿");
            DispatcherQueue.TryEnqueue(() =>
            {
                RenderAll();
                FitToPage();
            });
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Draft load failed");
            return false;
        }
    }

    private async void AutosaveTimer_Tick(object? sender, object e)
    {
        var version = _viewModel.ChangeVersion;
        if (!_viewModel.IsDirty ||
            _isAutosaving ||
            _isClosingForDraft ||
            !_isLoaded ||
            version == _lastAutosavedVersion)
        {
            return;
        }

        _isAutosaving = true;
        await _autosaveGate.WaitAsync();
        try
        {
            await _autosave.SaveAsync(
                _viewModel.Document,
                _assets.Images,
                _viewModel.CurrentFilePath,
                isDirty: true);
            _lastAutosavedVersion = version;
            AutosaveText.Text = $"已自動儲存 {DateTime.Now:HH:mm}";
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Autosave failed");
        }
        finally
        {
            _autosaveGate.Release();
            _isAutosaving = false;
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveAsync(saveAs: false);
    }

    private async void SaveAsButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveAsync(saveAs: true);
    }

    private async Task<bool> SaveAsync(bool saveAs)
    {
        try
        {
            var path = _viewModel.CurrentFilePath;
            if (saveAs || string.IsNullOrWhiteSpace(path))
            {
                var picker = new PlatformFileSavePicker(_appWindow.Id)
                {
                    SuggestedFileName = "我的作品",
                    CommitButtonText = "儲存",
                };

                var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!string.IsNullOrWhiteSpace(documents) && Directory.Exists(documents))
                {
                    picker.SuggestedStartFolder = documents;
                }

                picker.FileTypeChoices.Add("MyDrawVector 向量圖", [FileAssociationService.Extension]);
                var file = await picker.PickSaveFileAsync();
                if (file is null)
                {
                    return false;
                }

                path = file.Path;
            }

            if (!path.EndsWith(FileAssociationService.Extension, StringComparison.OrdinalIgnoreCase))
            {
                path += FileAssociationService.Extension;
            }

            await _fileService.SaveAsync(_viewModel.Document, _assets.Images, path);
            _viewModel.CurrentFilePath = path;
            _viewModel.IsDirty = false;
            _autosave.Delete();
            AutosaveText.Text = string.Empty;
            _settings.AddRecentFile(path);
            BuildRecentFilesMenu();
            _viewModel.SetStatus($"已儲存 {IOPath.GetFileName(path)}");
            UpdateChrome();
            return true;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Save failed");
            await ShowMessageAsync("儲存失敗", exception.Message);
            return false;
        }
    }

    private async Task<bool> ConfirmSaveAsync()
    {
        if (!_viewModel.IsDirty)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = CurrentDialogTheme,
            Title = "尚有未儲存的變更",
            Content = "是否要先儲存目前的文件？",
            PrimaryButtonText = "儲存",
            SecondaryButtonText = "不儲存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync();
        return result switch
        {
            ContentDialogResult.Primary => await SaveAsync(saveAs: false),
            ContentDialogResult.Secondary => true,
            _ => false,
        };
    }

    private async void ExportScale_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string tag } && double.TryParse(tag, out var scale))
        {
            await ExportRasterAsync(isJpeg: false, scale);
        }
    }

    private async void ExportJpgScale_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string tag } && double.TryParse(tag, out var scale))
        {
            await ExportRasterAsync(isJpeg: true, scale);
        }
    }

    private async Task ExportRasterAsync(bool isJpeg, double scale = 2.0)
    {
        try
        {
            var picker = new PlatformFileSavePicker(_appWindow.Id)
            {
                SuggestedFileName = GetSuggestedExportName(),
                CommitButtonText = "匯出",
            };

            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (!string.IsNullOrWhiteSpace(pictures) && Directory.Exists(pictures))
            {
                picker.SuggestedStartFolder = pictures;
            }

            if (isJpeg)
            {
                picker.FileTypeChoices.Add("JPG 圖片", [".jpg", ".jpeg"]);
            }
            else
            {
                picker.FileTypeChoices.Add("PNG 圖片", [".png"]);
            }

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            var snapshot = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(_viewModel.Document));
            var assets = GetExportAssets();
            var bytes = await Task.Run(() => isJpeg
                ? RasterExporter.ExportJpeg(snapshot, assets, scale)
                : RasterExporter.ExportPng(snapshot, assets, scale));

            await File.WriteAllBytesAsync(file.Path, bytes);

            _viewModel.SetStatus($"已匯出 {IOPath.GetFileName(file.Path)}");
            ShowExportToast(file.Path);
            UpdateChrome();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Raster export failed");
            await ShowMessageAsync("匯出失敗", exception.Message);
        }
    }

    private async void ExportSvg_Click(object sender, RoutedEventArgs e)
    {
        await ExportSvgAsync();
    }

    private async Task ExportSvgAsync()
    {
        try
        {
            var file = await PickExportFileAsync("SVG 向量圖", [".svg"]);
            if (file is null)
            {
                return;
            }

            var svg = SvgExporter.Export(_viewModel.Document, GetExportAssets());
            await File.WriteAllTextAsync(file.Path, svg, new UTF8Encoding(false));
            _viewModel.SetStatus($"已匯出 {IOPath.GetFileName(file.Path)}");
            ShowExportToast(file.Path);
            UpdateChrome();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "SVG export failed");
            await ShowMessageAsync("匯出失敗", exception.Message);
        }
    }

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        await ExportPdfAsync();
    }

    private async Task ExportPdfAsync()
    {
        try
        {
            var file = await PickExportFileAsync("PDF 文件", [".pdf"]);
            if (file is null)
            {
                return;
            }

            var pdf = PdfExporter.Export(_viewModel.Document, GetExportAssets());
            await File.WriteAllBytesAsync(file.Path, pdf);
            _viewModel.SetStatus($"已匯出 {IOPath.GetFileName(file.Path)}");
            ShowExportToast(file.Path);
            UpdateChrome();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "PDF export failed");
            await ShowMessageAsync("匯出失敗", exception.Message);
        }
    }

    private async Task<Microsoft.Windows.Storage.Pickers.PickFileResult?> PickExportFileAsync(
        string typeName,
        string[] extensions)
    {
        var picker = new PlatformFileSavePicker(_appWindow.Id)
        {
            SuggestedFileName = GetSuggestedExportName(),
            CommitButtonText = "匯出",
        };

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(documents) && Directory.Exists(documents))
        {
            picker.SuggestedStartFolder = documents;
        }

        picker.FileTypeChoices.Add(typeName, extensions);
        return await picker.PickSaveFileAsync();
    }

    private string GetSuggestedExportName()
    {
        var current = _viewModel.CurrentFilePath;
        if (!string.IsNullOrWhiteSpace(current))
        {
            var name = IOPath.GetFileNameWithoutExtension(current);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return "我的作品";
    }

    private Dictionary<string, byte[]> GetExportAssets()
    {
        return _assets.Images.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Data,
            StringComparer.OrdinalIgnoreCase);
    }

    private async void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        await Task.Yield();
        _viewModel.Undo();
    }

    private void RedoButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.Redo();
    }

    private void DeleteSelection()
    {
        var count = _viewModel.Selection.Count;
        if (count == 0)
        {
            return;
        }

        _viewModel.PushUndo();
        _viewModel.RemoveSelection();
        _viewModel.SetStatus($"已刪除 {count} 個物件");
        ShowDeleteToast(count);
    }

    private void ShowDeleteToast(int count)
    {
        HideExportToast();
        DeleteToastText.Text = count == 1 ? "已刪除 1 個物件" : $"已刪除 {count} 個物件";
        DeleteToast.Visibility = Visibility.Visible;
        _deleteToastTimer.Stop();
        _deleteToastTimer.Start();
    }

    private void HideDeleteToast()
    {
        _deleteToastTimer.Stop();
        DeleteToast.Visibility = Visibility.Collapsed;
    }

    private void DeleteToastUndo_Click(object sender, RoutedEventArgs e)
    {
        HideDeleteToast();
        _viewModel.Undo();
    }

    private void DeleteToastClose_Click(object sender, RoutedEventArgs e)
    {
        HideDeleteToast();
    }

    private void ShowExportToast(string filePath)
    {
        HideDeleteToast();
        _lastExportedFilePath = filePath;
        var fileName = IOPath.GetFileName(filePath);
        ExportToastText.Text = $"已匯出 {fileName}（點擊開啟檔案）";
        ExportToast.Visibility = Visibility.Visible;
        _exportToastTimer.Stop();
        _exportToastTimer.Start();
    }

    private void HideExportToast()
    {
        _exportToastTimer.Stop();
        ExportToast.Visibility = Visibility.Collapsed;
    }

    private async void ExportToastOpen_Click(object sender, RoutedEventArgs e)
    {
        var path = _lastExportedFilePath;
        HideExportToast();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _viewModel.SetStatus("找不到剛剛匯出的檔案");
            UpdateChrome();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unable to open exported file {Path}", path);
            await ShowMessageAsync("無法開啟檔案", exception.Message);
        }
    }

    private void ExportToastClose_Click(object sender, RoutedEventArgs e)
    {
        HideExportToast();
    }

    // ---------------------------------------------------------------- clipboard

    private void CopySelection()
    {
        if (!_viewModel.HasSelection)
        {
            return;
        }

        _objectClipboard = _viewModel.CloneSelection();
        _viewModel.SetStatus("已複製選取物件");
    }

    private void CutSelection()
    {
        if (!_viewModel.HasSelection)
        {
            return;
        }

        CopySelection();
        _viewModel.PushUndo();
        _viewModel.RemoveSelection();
        _viewModel.SetStatus("已剪下選取物件");
    }

    private async Task PasteAsync()
    {
        if (!CanCreateOnCurrentLayer())
        {
            return;
        }

        if (_objectClipboard.Count > 0)
        {
            _viewModel.PushUndo();
            foreach (var image in _objectClipboard.OfType<ImageObject>())
            {
                var stored = _assets.Find(image.AssetId);
                if (stored is not null)
                {
                    _viewModel.Document.AddAsset(stored.Info);
                }
            }

            _viewModel.PasteClones(_objectClipboard);
            _viewModel.SetStatus("已貼上物件");
            return;
        }

        try
        {
            var data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await data.GetBitmapAsync();
                using var stream = await reference.OpenReadAsync();
                var bytes = await ReadStreamBytesAsync(stream);
                await AddImageObjectAsync(
                    bytes,
                    ".png",
                    ScreenToWorld(new Point(CanvasHost.ActualWidth / 2, CanvasHost.ActualHeight / 2)));
                _viewModel.SetStatus("已貼上圖片");
                return;
            }

            if (data.Contains(StandardDataFormats.Text))
            {
                var text = await data.GetTextAsync();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var center = ScreenToWorld(new Point(CanvasHost.ActualWidth / 2, CanvasHost.ActualHeight / 2));
                    _viewModel.PushUndo();
                    var textObject = new TextObject
                    {
                        Text = text,
                        Transform = new ObjectTransform
                        {
                            CenterX = center.X,
                            CenterY = center.Y,
                            Width = Math.Max(240, Math.Min(640, text.Length * 16)),
                            Height = 100,
                        },
                    };
                    ApplyTextStyle(textObject);
                    _viewModel.AddObject(textObject);
                    _viewModel.SetStatus("已貼上文字");
                    return;
                }
            }

            _viewModel.SetStatus("剪貼簿沒有可貼上的圖片或文字");
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Paste failed");
            await ShowMessageAsync("貼上失敗", exception.Message);
        }
    }

    private static async Task<byte[]> ReadStreamBytesAsync(IRandomAccessStream stream)
    {
        var size = (uint)stream.Size;
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync(size);
        var bytes = new byte[size];
        reader.ReadBytes(bytes);
        return bytes;
    }

    // ---------------------------------------------------------------- keyboard

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Menu)
        {
            e.Handled = true;
            return;
        }

        if (IsKeyDown(VirtualKey.Control))
        {
            if (IsTextInputFocused() &&
                e.Key is VirtualKey.C or VirtualKey.V or VirtualKey.X or VirtualKey.A or VirtualKey.Z or VirtualKey.Y or VirtualKey.D or VirtualKey.G)
            {
                return;
            }

            switch (e.Key)
            {
                case VirtualKey.Z:
                    if (IsKeyDown(VirtualKey.Shift))
                    {
                        _viewModel.Redo();
                    }
                    else
                    {
                        _viewModel.Undo();
                    }

                    break;
                case VirtualKey.Y:
                    _viewModel.Redo();
                    break;
                case VirtualKey.S:
                    _ = SaveAsync(saveAs: IsKeyDown(VirtualKey.Shift));
                    break;
                case VirtualKey.O:
                    _ = PickAndOpenAsync();
                    break;
                case VirtualKey.N:
                    _ = NewDocumentAsync();
                    break;
                case VirtualKey.C:
                    CopySelection();
                    break;
                case VirtualKey.V:
                    _ = PasteAsync();
                    break;
                case VirtualKey.X:
                    CutSelection();
                    break;
                case VirtualKey.D:
                    DuplicateSelection();
                    break;
                case VirtualKey.A:
                    SelectAllObjects();
                    break;
                case VirtualKey.G:
                    if (IsKeyDown(VirtualKey.Shift))
                    {
                        UngroupSelection();
                    }
                    else
                    {
                        GroupSelection();
                    }

                    break;
                case VirtualKey.Number0:
                case VirtualKey.NumberPad0:
                    SetZoomAtCenter(1.0);
                    break;
                case VirtualKey.Number1:
                case VirtualKey.NumberPad1:
                    FitToPage();
                    break;
                case VirtualKey.Add:
                case (VirtualKey)VkOemPlus:
                    SetZoomAtCenter(_zoom * 1.25);
                    break;
                case VirtualKey.Subtract:
                case (VirtualKey)VkOemMinus:
                    SetZoomAtCenter(_zoom / 1.25);
                    break;
                default:
                    return;
            }

            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Space)
        {
            return;
        }

        if (IsTextInputFocused())
        {
            return;
        }

        if (!IsKeyDown(VirtualKey.Menu))
        {
            var shortcutTool = e.Key switch
            {
                VirtualKey.V => EditorTool.Select,
                VirtualKey.R => EditorTool.Rectangle,
                VirtualKey.E => EditorTool.Ellipse,
                VirtualKey.L => EditorTool.Line,
                VirtualKey.T => EditorTool.Text,
                VirtualKey.I => EditorTool.Image,
                VirtualKey.P => EditorTool.Pencil,
                VirtualKey.H => EditorTool.Pan,
                _ => (EditorTool?)null,
            };

            if (shortcutTool is not null)
            {
                if (shortcutTool.Value == EditorTool.Image)
                {
                    RequestInsertImage();
                }
                else
                {
                    SetTool(shortcutTool.Value);
                }

                e.Handled = true;
                return;
            }
        }

        if (e.Key == VirtualKey.Tab && FocusSink.FocusState != FocusState.Unfocused)
        {
            if (CycleSelection(IsKeyDown(VirtualKey.Shift)))
            {
                e.Handled = true;
            }

            return;
        }

        if (e.Key == VirtualKey.Delete || e.Key == VirtualKey.Back)
        {
            if (_isDrawingPolygon)
            {
                UndoLastDraftPolygonVertex();
                e.Handled = true;
                return;
            }

            if (_editingPolygon is not null)
            {
                if (_selectedVertexIndex >= 0)
                {
                    DeletePolygonVertex(_editingPolygon, _selectedVertexIndex);
                }

                e.Handled = true;
                return;
            }

            DeleteSelection();
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            if (_isDrawingPolygon)
            {
                FinishPolygonDraft();
                e.Handled = true;
                return;
            }

            if (_editingPolygon is not null)
            {
                ExitPolygonEditMode();
                e.Handled = true;
                return;
            }
        }

        if (e.Key == VirtualKey.Escape)
        {
            if (_isDrawingPolygon)
            {
                CancelPolygonDraft();
                e.Handled = true;
                return;
            }

            if (_editingPolygon is not null)
            {
                ExitPolygonEditMode();
                e.Handled = true;
                return;
            }

            CancelInteraction();
            _viewModel.ClearSelection();
            e.Handled = true;
            return;
        }

        if (!_viewModel.HasSelection)
        {
            return;
        }

        var step = IsKeyDown(VirtualKey.Shift) ? 10.0 : 1.0;
        var dx = e.Key switch
        {
            VirtualKey.Left => -step,
            VirtualKey.Right => step,
            _ => 0.0,
        };
        var dy = e.Key switch
        {
            VirtualKey.Up => -step,
            VirtualKey.Down => step,
            _ => 0.0,
        };

        if (dx == 0 && dy == 0)
        {
            return;
        }

        _viewModel.PushUndo();
        var movedPolygons = _viewModel.Selection.OfType<PolygonObject>().ToList();
        foreach (var item in _viewModel.Selection)
        {
            item.Transform.CenterX += dx;
            item.Transform.CenterY += dy;
        }

        VertexJointService.TranslateJointPartners(_viewModel.Document, movedPolygons);
        _viewModel.MarkDirty();
        e.Handled = true;
    }

    private void RootGrid_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space)
        {
            e.Handled = false;
        }
    }

    private bool IsTextInputFocused()
    {
        var focused = FocusManager.GetFocusedElement(RootGrid.XamlRoot);
        return focused is TextBox or RichEditBox or NumberBox or ComboBox;
    }

    private bool CycleSelection(bool backwards)
    {
        var selectable = _viewModel.Document.OrderedObjects()
            .Where(item =>
                item.IsVisible &&
                _viewModel.Document.FindLayer(item.LayerId) is { IsVisible: true, IsLocked: false })
            .ToList();
        if (selectable.Count == 0)
        {
            return false;
        }

        var current = PrimarySelection;
        var index = current is null ? -1 : selectable.FindIndex(item => item.Id == current.Id);
        var next = backwards
            ? (index <= 0 ? selectable.Count - 1 : index - 1)
            : (index + 1) % selectable.Count;
        var target = selectable[next];
        if (_viewModel.Document.FindLayer(target.LayerId) is { } layer)
        {
            _viewModel.SetCurrentLayer(layer);
        }

        _viewModel.Select(target, additive: false);
        return true;
    }

    private static bool IsKeyDown(VirtualKey key)
    {
        if (key == VirtualKey.Menu)
        {
            return (GetAsyncKeyState((int)VirtualKey.Menu) & 0x8000) != 0;
        }

        return InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private void CutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        CutSelection();
    }

    private void CopyMenuItem_Click(object sender, RoutedEventArgs e)
    {
        CopySelection();
    }

    private async void PasteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await PasteAsync();
    }

    private void DuplicateMenuItem_Click(object sender, RoutedEventArgs e)
    {
        DuplicateSelection();
    }

    private void DeleteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        DeleteSelection();
    }

    private void GroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        GroupSelection();
    }

    private void UngroupMenuItem_Click(object sender, RoutedEventArgs e)
    {
        UngroupSelection();
    }

    private void GroupSelection()
    {
        if (!_viewModel.CanGroupSelection)
        {
            return;
        }

        ExitPolygonEditMode();
        _viewModel.PushUndo();
        if (_viewModel.GroupSelection())
        {
            _viewModel.SetStatus($"已將 {_viewModel.Selection.Count} 個物件設為群組");
            UpdateInspector();
            UpdateChrome();
        }
    }

    private void UngroupSelection()
    {
        if (!_viewModel.CanUngroupSelection)
        {
            return;
        }

        _viewModel.PushUndo();
        if (_viewModel.UngroupSelection())
        {
            _viewModel.SetStatus("已取消群組");
            UpdateInspector();
            UpdateChrome();
        }
    }

    private void SelectAllMenuItem_Click(object sender, RoutedEventArgs e)
    {
        SelectAllObjects();
    }

    private void DuplicateSelection()
    {
        if (!_viewModel.HasSelection || !CanCreateOnCurrentLayer())
        {
            return;
        }

        _viewModel.PushUndo();
        _viewModel.DuplicateSelection();
    }

    private void SelectAllObjects()
    {
        ExitPolygonEditMode();
        _viewModel.SelectMany(_viewModel.Document.OrderedObjects().Where(o =>
        {
            var layer = _viewModel.Document.FindLayer(o.LayerId);
            return o.IsVisible && !o.IsLocked && layer is not null && layer.IsVisible && !layer.IsLocked;
        }));
    }

    // ---------------------------------------------------------------- menus

    private void RegisterAssociation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _association.Register();
            _viewModel.SetStatus("已建立／更新 .mydraw 檔案關聯");
            UpdateChrome();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Register association failed");
            _ = ShowMessageAsync("建立檔案關聯失敗", exception.Message);
        }
    }

    private void UnregisterAssociation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _association.Unregister();
            _viewModel.SetStatus("已移除 .mydraw 檔案關聯");
            UpdateChrome();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unregister association failed");
            _ = ShowMessageAsync("移除檔案關聯失敗", exception.Message);
        }
    }

    private async void Preferences_Click(object sender, RoutedEventArgs e)
    {
        var themeCombo = new ComboBox
        {
            Header = _resourceLoader.GetString("PreferencesThemeHeader"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        themeCombo.Items.Add(new ComboBoxItem { Content = _resourceLoader.GetString("ThemeSystem"), Tag = "System" });
        themeCombo.Items.Add(new ComboBoxItem { Content = _resourceLoader.GetString("ThemeLight"), Tag = "Light" });
        themeCombo.Items.Add(new ComboBoxItem { Content = _resourceLoader.GetString("ThemeDark"), Tag = "Dark" });
        themeCombo.SelectedIndex = _themeMode switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0,
        };

        var themeColorCombo = new ComboBox
        {
            Header = _resourceLoader.GetString("PreferencesThemeColorHeader"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        foreach (var option in AppThemePalette.All)
        {
            var name = _resourceLoader.GetString(option.NameResourceKey);
            var itemContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
            };
            itemContent.Children.Add(new Border
            {
                Width = 20,
                Height = 20,
                Background = new SolidColorBrush(option.Color),
                CornerRadius = new CornerRadius(4),
            });
            itemContent.Children.Add(new TextBlock
            {
                Text = name,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var item = new ComboBoxItem
            {
                Content = itemContent,
                Tag = option.Id,
            };
            AutomationProperties.SetName(item, name);
            themeColorCombo.Items.Add(item);
        }

        themeColorCombo.SelectedIndex = Math.Max(
            0,
            AppThemePalette.All.ToList().FindIndex(option => option.Id == _themeColor));
        themeColorCombo.SelectionChanged += ThemeColorCombo_SelectionChanged;

        var registerButton = new Button { Content = _resourceLoader.GetString("RegisterAssociation") };
        registerButton.Click += RegisterAssociation_Click;
        var unregisterButton = new Button { Content = _resourceLoader.GetString("UnregisterAssociation") };
        unregisterButton.Click += UnregisterAssociation_Click;

        var associationButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
        };
        associationButtons.Children.Add(registerButton);
        associationButtons.Children.Add(unregisterButton);

        var content = new StackPanel
        {
            Width = 380,
            Margin = new Thickness(0, 0, 16, 0),
            Spacing = 16,
        };
        content.Children.Add(themeCombo);
        content.Children.Add(themeColorCombo);
        content.Children.Add(new TextBlock { Text = _resourceLoader.GetString("AssociationHeader"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        content.Children.Add(associationButtons);

        var scrollContent = new ScrollViewer
        {
            MaxHeight = 520,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = CurrentDialogTheme,
            Title = _resourceLoader.GetString("PreferencesTitle"),
            Content = scrollContent,
            PrimaryButtonText = _resourceLoader.GetString("Apply"),
            CloseButtonText = _resourceLoader.GetString("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var mode = (themeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";
        _themeMode = mode;
        _settings.Current.ThemeMode = mode;
        _settings.Save();
        ApplyTheme();
        _viewModel.SetStatus("已套用偏好設定");
        UpdateChrome();
    }

    private void ThemeColorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string id } })
        {
            return;
        }

        var themeColor = AppThemePalette.Normalize(id);
        if (themeColor == _themeColor)
        {
            return;
        }

        _themeColor = themeColor;
        _settings.Current.ThemeColor = themeColor;
        _settings.Save();
        ApplyTheme();
    }

    private void ApplyPagePreset(string preset)
    {
        var (width, height, name) = preset switch
        {
            "A4P" => (794d, 1123d, "A4-portrait"),
            "A3L" => (1587d, 1123d, "A3-landscape"),
            "LetterL" => (1056d, 816d, "Letter-landscape"),
            "Wide" => (1280d, 720d, "16-9"),
            _ => (1123d, 794d, "A4-landscape"),
        };

        var canvas = _viewModel.Document.Canvas;
        if (canvas.Width == width && canvas.Height == height)
        {
            return;
        }

        _viewModel.PushUndo();
        canvas.Width = width;
        canvas.Height = height;
        canvas.Preset = name;
        _hasFitted = false;
        _viewModel.MarkDirty();
        DispatcherQueue.TryEnqueue(() =>
        {
            RenderAll();
            FitToPage();
        });
        _viewModel.SetStatus($"畫布已切換為 {width:0} × {height:0}");
    }

    private async void About_Click(object sender, RoutedEventArgs e)
    {
        var assembly = typeof(App).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = !string.IsNullOrWhiteSpace(informational)
            ? informational.Split('+')[0]
            : assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version
                ?? assembly.GetName().Version?.ToString(3)
                ?? "1.0.0";
        var fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        var versionLine = string.IsNullOrWhiteSpace(fileVersion)
            ? $"MyDrawVector（我的向量畫布）{version}"
            : $"MyDrawVector（我的向量畫布）{version}（{fileVersion}）";
        await ShowMessageAsync(
            "關於 MyDrawVector",
            $"{versionLine}\n\n" +
            "給國小、國中、高中學生的向量繪圖工具。\n" +
            "所有作品與圖片都只留在本機，不會上傳網路。\n\n" +
            "檔案格式：.mydraw（ZIP：JSON + 圖片）\n" +
            "免安裝版本，可攜帶資料夾使用。");
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = CurrentDialogTheme,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "關閉",
            };
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unable to show dialog");
        }
    }

    private async void Shortcuts_Click(object sender, RoutedEventArgs e)
    {
        var lines = new[]
        {
            "檔案",
            "　Ctrl+N 新增　Ctrl+O 開啟　Ctrl+S 儲存　Ctrl+Shift+S 另存",
            "　Ctrl+0 重設 100%　Ctrl+1 適合視窗　Ctrl++ / Ctrl+- 縮放",
            "",
            "編輯",
            "　Ctrl+Z 復原　Ctrl+Y / Ctrl+Shift+Z 重做",
            "　Ctrl+C 複製　Ctrl+V 貼上　Ctrl+X 剪下　Ctrl+D 再製",
            "　Ctrl+G 群組　Ctrl+Shift+G 取消群組",
            "　Ctrl+A 全選　Delete 刪除　Esc 取消／取消選取　Tab 切換物件",
            "",
            "工具",
            "　V 選取　R 矩形　E 橢圓　L 直線　T 文字　I 插入圖片　P 鉛筆　H 平移",
            "",
            "畫布",
            "　滾輪以游標為中心縮放　空白鍵＋拖曳／中鍵拖曳平移",
            "　方向鍵微調 1 DIP　Shift＋方向鍵微調 10 DIP",
            "　Shift＋拖曳 正方形／正圓　Shift＋旋轉 每 15° 吸附",
            "　拖曳時按住 Alt 暫時關閉格線吸附",
        };

        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = CurrentDialogTheme,
                Title = "快捷鍵一覽",
                Content = new ScrollViewer
                {
                    MaxHeight = 420,
                    Content = new TextBlock
                    {
                        Text = string.Join(Environment.NewLine, lines),
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 24,
                    },
                },
                CloseButtonText = "關閉",
            };
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unable to show shortcuts dialog");
        }
    }

    private enum DragMode
    {
        None,
        Pan,
        Move,
        Resize,
        Rotate,
        Marquee,
        Shape,
        Pencil,
        PolygonVertex,
    }
}


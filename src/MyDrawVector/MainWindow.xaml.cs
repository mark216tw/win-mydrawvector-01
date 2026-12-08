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

    private static readonly FontOption[] CuratedFonts =
    [
        new("細明體", "細明體"),
        new("新細明體", "新細明體"),
        new("標楷體", "標楷體"),
        new("Microsoft JhengHei", "微軟正黑"),
        new("Segoe UI", "Segoe UI"),
        new("Arial", "Arial"),
        new("Times New Roman", "Times New Roman"),
        new("Calibri", "Calibri"),
        new("Verdana", "Verdana"),
        new("Comic Sans MS", "Comic Sans MS"),
        new("Consolas", "Consolas"),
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
    private readonly List<FontOption> _fonts = [.. CuratedFonts];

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
    private PointD _lineDragFixedEndpoint;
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
            if (!_suppressInspectorAutoSwitch)
            {
                if (_viewModel.Selection.Count > 0)
                {
                    InspectorTabs.SelectedItem = InspectorObjectTab;
                }
                else if (ReferenceEquals(InspectorTabs.SelectedItem, InspectorObjectTab))
                {
                    InspectorTabs.SelectedItem = InspectorCanvasTab;
                }
            }

            UpdateChrome();
        };

        InspectorTabs.SelectedItem = InspectorCanvasTab;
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

    private void InitializeCanvasBackgroundColors()
    {
        for (var index = 0; index < CanvasBackgroundPalette.All.Count; index++)
        {
            var option = CanvasBackgroundPalette.All[index];
            var name = _resourceLoader.GetString(option.NameResourceKey);
            var button = new Button
            {
                Width = 36,
                Height = 36,
                Padding = new Thickness(4),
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
            Grid.SetRow(button, index / 7);
            Grid.SetColumn(button, index % 7);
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
        FillColorButton.PickerTheme = theme;
        StrokeColorButton.PickerTheme = theme;
        PencilColorButton.PickerTheme = theme;
        TextColorButton.PickerTheme = theme;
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

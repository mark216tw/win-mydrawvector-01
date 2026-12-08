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
                            Height = 60,
                        },
                    };
                    ApplyTextStyle(textObject);
                    textObject.Transform.Height = ExportTextLayout.MeasureContentHeight(textObject);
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

        var autoSwitchToSelectToggle = new ToggleSwitch
        {
            Header = _resourceLoader.GetString("PreferencesAutoSwitchToSelectHeader"),
            OnContent = _resourceLoader.GetString("ToggleOn"),
            OffContent = _resourceLoader.GetString("ToggleOff"),
            IsOn = _settings.Current.AutoSwitchToSelectAfterDraw,
        };
        AutomationProperties.SetName(
            autoSwitchToSelectToggle,
            _resourceLoader.GetString("PreferencesAutoSwitchToSelectHeader"));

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
        content.Children.Add(autoSwitchToSelectToggle);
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
        _settings.Current.AutoSwitchToSelectAfterDraw = autoSwitchToSelectToggle.IsOn;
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

}

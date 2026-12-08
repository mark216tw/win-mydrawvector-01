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

}

using MyDrawVector.Core.Models;
using MyDrawVector.Core.Serialization;

namespace MyDrawVector.Services;

public sealed class FileService
{
    public Task SaveAsync(
        Document document,
        IReadOnlyDictionary<string, StoredImage> images,
        string path)
    {
        var (documentJson, assetInfos) = DocumentPackageService.CreateSnapshot(document, pruneUnusedAssets: true);
        var assets = images.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Data,
            StringComparer.OrdinalIgnoreCase);
        return Task.Run(() => DocumentPackageService.SaveSnapshotAsync(documentJson, assetInfos, assets, path));
    }

    public Task<(Document Document, Dictionary<string, byte[]> Assets)> OpenAsync(string path)
    {
        return DocumentPackageService.OpenAsync(path);
    }
}

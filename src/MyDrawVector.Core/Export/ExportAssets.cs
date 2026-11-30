using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Export;

internal static class ExportAssets
{
    public static byte[]? Find(
        Document document,
        IReadOnlyDictionary<string, byte[]> assets,
        ImageObject image)
    {
        if (assets.TryGetValue(image.AssetId, out var data) && data.Length > 0)
        {
            return data;
        }

        return null;
    }

    public static string GetMimeType(Document document, ImageObject image, byte[] data)
    {
        var fileName = document.FindAsset(image.AssetId)?.FileName;
        var extension = string.IsNullOrWhiteSpace(fileName)
            ? string.Empty
            : Path.GetExtension(fileName).ToLowerInvariant();

        return extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            _ => DetectMimeType(data),
        };
    }

    private static string DetectMimeType(byte[] data)
    {
        if (data.Length >= 8 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            return "image/png";
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (data.Length >= 3 &&
            data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46)
        {
            return "image/gif";
        }

        if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D)
        {
            return "image/bmp";
        }

        return "image/png";
    }
}

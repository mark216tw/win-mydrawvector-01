using PdfSharp.Fonts;
using SkiaSharp;

namespace MyDrawVector.Core.Export;

internal static class ExportFontResolver
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, byte[]> FontData = new(StringComparer.Ordinal);
    private static bool _registered;

    public static SKTypeface GetTypeface(string? familyName, int weight, bool italic)
    {
        var family = string.IsNullOrWhiteSpace(familyName) ? "Segoe UI" : familyName.Trim();
        var slant = italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright;
        return SKTypeface.FromFamilyName(family, new SKFontStyle(weight, 5, slant))
            ?? SKTypeface.FromFamilyName(family)
            ?? SKTypeface.Default;
    }

    public static void EnsureRegistered()
    {
        lock (Sync)
        {
            if (_registered)
            {
                return;
            }

            GlobalFontSettings.FontResolver = new WindowsFontResolver();
            _registered = true;
        }
    }

    private sealed class WindowsFontResolver : IFontResolver
    {
        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            var weight = isBold ? 700 : 400;
            var key = $"{familyName}|{weight}|{(isItalic ? "italic" : "normal")}";

            lock (Sync)
            {
                if (!FontData.ContainsKey(key))
                {
                    var typeface = GetTypeface(familyName, weight, isItalic);
                    FontData[key] = FontTableExtractor.Extract(typeface);
                }
            }

            return new FontResolverInfo(key);
        }

        public byte[]? GetFont(string faceName)
        {
            lock (Sync)
            {
                return FontData.GetValueOrDefault(faceName);
            }
        }
    }
}

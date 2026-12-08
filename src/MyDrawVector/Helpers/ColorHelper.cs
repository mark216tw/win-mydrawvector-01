using System.Collections.Concurrent;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace MyDrawVector.Helpers;

public static class ColorHelper
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);
    public static Color FromHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Colors.Black;
        }

        var hex = value.AsSpan().Trim();
        if (hex.StartsWith("#"))
        {
            hex = hex[1..];
        }

        if (hex.Length == 3)
        {
            Span<char> expanded = stackalloc char[6];
            expanded[0] = expanded[1] = hex[0];
            expanded[2] = expanded[3] = hex[1];
            expanded[4] = expanded[5] = hex[2];
            if (byte.TryParse(expanded[..2], System.Globalization.NumberStyles.HexNumber, null, out var r3) &&
                byte.TryParse(expanded[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g3) &&
                byte.TryParse(expanded[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b3))
            {
                return Color.FromArgb(255, r3, g3, b3);
            }

            return Colors.Black;
        }

        if (hex.Length == 6 &&
            byte.TryParse(hex[..2], System.Globalization.NumberStyles.HexNumber, null, out var r6) &&
            byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g6) &&
            byte.TryParse(hex[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b6))
        {
            return Color.FromArgb(255, r6, g6, b6);
        }

        if (hex.Length == 8 &&
            byte.TryParse(hex[..2], System.Globalization.NumberStyles.HexNumber, null, out var a) &&
            byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(hex[4..6], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(hex[6..8], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Color.FromArgb(a, r, g, b);
        }

        return Colors.Black;
    }

    public static string ToHex(Color color)
    {
        return $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    public static SolidColorBrush Brush(string? value)
    {
        if (!string.IsNullOrEmpty(value) && BrushCache.TryGetValue(value, out var direct))
        {
            return direct;
        }

        var color = FromHex(value);
        var key = ToHex(color);
        var brush = BrushCache.GetOrAdd(key, _ => new SolidColorBrush(color));
        if (!string.IsNullOrEmpty(value) && !string.Equals(value, key, StringComparison.OrdinalIgnoreCase))
        {
            BrushCache.TryAdd(value, brush);
        }

        return brush;
    }
}

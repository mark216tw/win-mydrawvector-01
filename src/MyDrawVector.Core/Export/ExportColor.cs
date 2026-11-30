using System.Globalization;

namespace MyDrawVector.Core.Export;

public readonly record struct ExportColor(byte A, byte R, byte G, byte B)
{
    public static ExportColor Black { get; } = new(255, 0, 0, 0);

    public static ExportColor Transparent { get; } = new(0, 0, 0, 0);

    public static ExportColor Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Black;
        }

        var hex = value.Trim();
        if (hex.StartsWith('#'))
        {
            hex = hex[1..];
        }

        return hex.Length switch
        {
            3 => ParseRgb(hex),
            4 => ParseArgb(hex),
            6 => ParseRgb(hex),
            8 => ParseArgb(hex),
            _ => Black,
        };
    }

    public ExportColor WithOpacity(double opacity)
    {
        var clamped = Math.Clamp(opacity, 0, 1);
        return this with { A = (byte)Math.Round(A * clamped, MidpointRounding.AwayFromZero) };
    }

    public string ToSvgHex()
    {
        return $"#{R:X2}{G:X2}{B:X2}";
    }

    public string ToSvgOpacity()
    {
        return (A / 255d).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static ExportColor ParseRgb(string hex)
    {
        if (hex.Length == 3)
        {
            hex = string.Concat(hex.Select(ch => $"{ch}{ch}"));
        }

        return TryParse(hex, 6, out _, out var r, out var g, out var b)
            ? new ExportColor(255, r, g, b)
            : Black;
    }

    private static ExportColor ParseArgb(string hex)
    {
        if (hex.Length == 4)
        {
            hex = string.Concat(hex.Select(ch => $"{ch}{ch}"));
        }

        return TryParse(hex, 8, out var a, out var r, out var g, out var b)
            ? new ExportColor(a, r, g, b)
            : Black;
    }

    private static bool TryParse(string hex, int length, out byte a, out byte r, out byte g, out byte b)
    {
        a = 255;
        r = 0;
        g = 0;
        b = 0;

        if (hex.Length != length)
        {
            return false;
        }

        if (length == 8)
        {
            return byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)
                && byte.TryParse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
                && byte.TryParse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
                && byte.TryParse(hex[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
        }

        return byte.TryParse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(hex[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(hex[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }
}

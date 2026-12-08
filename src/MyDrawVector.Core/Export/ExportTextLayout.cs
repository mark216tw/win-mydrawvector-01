using MyDrawVector.Core.Models;
using SkiaSharp;

namespace MyDrawVector.Core.Export;

public sealed class ExportTextLines
{
    public ExportTextLines(IReadOnlyList<string> lines, double lineHeight, double baseline, double topOffset = 0)
    {
        Lines = lines;
        LineHeight = lineHeight;
        Baseline = baseline;
        TopOffset = topOffset;
    }

    public IReadOnlyList<string> Lines { get; }

    public double LineHeight { get; }

    public double Baseline { get; }

    public double TopOffset { get; }
}

public readonly record struct TextCanvasLayout(bool IsMultiLine, double TopOffset);

public static class ExportTextLayout
{
    public static ExportTextLines Build(TextObject text)
    {
        var fontSize = Math.Clamp(text.FontSize, 6, TextObject.MaxFontSize);
        var lineHeight = Math.Max(1, fontSize * Math.Max(0.1, text.LineSpacing));
        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        var typeface = ExportFontResolver.GetTypeface(text.FontFamily, weight, text.Italic);

        using var font = new SKFont(typeface, (float)fontSize);
        var metrics = font.Metrics;
        var baseline = Math.Max(fontSize * 0.8, -metrics.Ascent);
        var lines = Wrap(text.Text ?? string.Empty, Math.Max(1, text.Transform.Width), font);
        var (inkTop, inkBottom) = MeasureInkVerticalBounds(lines, lineHeight, baseline, font, metrics, fontSize, text.Underline);
        var topOffset = ComputeCenteredTopOffset(text.Transform.Height, inkTop, inkBottom);
        return new ExportTextLines(lines, lineHeight, baseline, topOffset);
    }

    public static TextCanvasLayout GetCanvasLayout(TextObject text)
    {
        var fontSize = Math.Clamp(text.FontSize, 6, TextObject.MaxFontSize);
        var lineHeight = Math.Max(1, fontSize * Math.Max(0.1, text.LineSpacing));
        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        var typeface = ExportFontResolver.GetTypeface(text.FontFamily, weight, text.Italic);

        using var font = new SKFont(typeface, (float)fontSize);
        var metrics = font.Metrics;
        var baseline = Math.Max(0, -metrics.Ascent);
        var lines = Wrap(text.Text ?? string.Empty, Math.Max(1, text.Transform.Width), font);
        var (inkTop, inkBottom) = MeasureInkVerticalBounds(lines, lineHeight, baseline, font, metrics, fontSize, text.Underline);
        var topOffset = ComputeCenteredTopOffset(text.Transform.Height, inkTop, inkBottom);
        return new TextCanvasLayout(lines.Count > 1, topOffset);
    }

    public static double MeasureContentHeight(TextObject text)
    {
        var fontSize = Math.Clamp(text.FontSize, 6, TextObject.MaxFontSize);
        var lineHeight = Math.Max(1, fontSize * Math.Max(0.1, text.LineSpacing));
        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        var typeface = ExportFontResolver.GetTypeface(text.FontFamily, weight, text.Italic);

        using var font = new SKFont(typeface, (float)fontSize);
        var metrics = font.Metrics;
        var baseline = Math.Max(fontSize * 0.8, -metrics.Ascent);
        var lines = Wrap(text.Text ?? string.Empty, Math.Max(1, text.Transform.Width), font);
        var (inkTop, inkBottom) = MeasureInkVerticalBounds(lines, lineHeight, baseline, font, metrics, fontSize, text.Underline);
        var inkHeight = Math.Max(fontSize, inkBottom - inkTop);
        var verticalPadding = Math.Max(12.0, fontSize * 0.35);
        return Math.Ceiling(inkHeight + verticalPadding);
    }

    private static (double InkTop, double InkBottom) MeasureInkVerticalBounds(
        IReadOnlyList<string> lines,
        double lineHeight,
        double baseline,
        SKFont font,
        SKFontMetrics metrics,
        double fontSize,
        bool underline)
    {
        if (lines.Count == 0)
        {
            var fallbackHeight = Math.Max(1, baseline + Math.Max(0, metrics.Descent));
            return (0, fallbackHeight);
        }

        var hasInk = false;
        var minTop = double.PositiveInfinity;
        var maxBottom = double.NegativeInfinity;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            font.MeasureText(line, out var bounds);
            if (bounds.Height <= 0)
            {
                continue;
            }

            var lineBaseline = baseline + (i * lineHeight);
            minTop = Math.Min(minTop, lineBaseline + bounds.Top);
            maxBottom = Math.Max(maxBottom, lineBaseline + bounds.Bottom);
            hasInk = true;
        }

        if (!hasInk)
        {
            var fallbackTop = metrics.CapHeight > 0 ? Math.Max(0, baseline - metrics.CapHeight) : 0;
            var fallbackBottom = ((lines.Count - 1) * lineHeight) + baseline + Math.Max(0, metrics.Descent);
            return (fallbackTop, Math.Max(fallbackTop + 1, fallbackBottom));
        }

        if (underline)
        {
            var underlineBottom = ((lines.Count - 1) * lineHeight) + (fontSize * 0.94) + Math.Max(0.5, fontSize * 0.06);
            maxBottom = Math.Max(maxBottom, underlineBottom);
        }

        return (minTop, maxBottom);
    }

    private static double ComputeCenteredTopOffset(double boxHeight, double inkTop, double inkBottom)
    {
        var safeBoxHeight = Math.Max(1, boxHeight);
        var inkHeight = Math.Max(1, inkBottom - inkTop);
        if (inkHeight > safeBoxHeight)
        {
            return -inkTop;
        }

        var inkCenter = (inkTop + inkBottom) * 0.5;
        return (safeBoxHeight * 0.5) - inkCenter;
    }

    public static double FitFontSize(TextObject text)
    {
        return FitFontSize(text, text.Transform.Width, text.Transform.Height);
    }

    public static double FitFontSize(TextObject text, double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            return TextObject.MinFontSize;
        }

        var lineSpacing = Math.Max(0.1, text.LineSpacing);
        var content = text.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content))
        {
            var emptySize = Math.Floor((height / lineSpacing) * 10.0) / 10.0;
            return Math.Clamp(emptySize, TextObject.MinFontSize, TextObject.MaxFontSize);
        }

        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        var typeface = ExportFontResolver.GetTypeface(text.FontFamily, weight, text.Italic);
        var paragraphs = content
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        var availableWidth = Math.Max(1, width - Math.Max(2.0, width * 0.02));
        var availableHeight = Math.Max(1, height);

        var lo = TextObject.MinFontSize;
        var hi = TextObject.MaxFontSize;
        if (!Fits(paragraphs, typeface, lo, lineSpacing, availableWidth, availableHeight))
        {
            return lo;
        }

        if (Fits(paragraphs, typeface, hi, lineSpacing, availableWidth, availableHeight))
        {
            return hi;
        }

        for (var i = 0; i < 15; i++)
        {
            var mid = (lo + hi) * 0.5;
            if (Fits(paragraphs, typeface, mid, lineSpacing, availableWidth, availableHeight))
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Math.Clamp(Math.Floor(lo * 10.0) / 10.0, TextObject.MinFontSize, TextObject.MaxFontSize);
    }

    private static bool Fits(
        string[] paragraphs,
        SKTypeface typeface,
        double fontSize,
        double lineSpacing,
        double availableWidth,
        double availableHeight)
    {
        var lineHeight = Math.Max(1, fontSize * lineSpacing);
        if (lineHeight > availableHeight)
        {
            return false;
        }

        using var font = new SKFont(typeface, (float)fontSize);
        var metrics = font.Metrics;
        var baseline = Math.Max(fontSize * 0.8, -metrics.Ascent);
        var descent = Math.Max(0, metrics.Descent);

        var totalLines = 0;
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length == 0)
            {
                totalLines++;
                if (!HeightFits(totalLines, lineHeight, baseline, descent, availableHeight))
                {
                    return false;
                }

                continue;
            }

            if (font.MeasureText(paragraph) <= availableWidth)
            {
                totalLines++;
                if (!HeightFits(totalLines, lineHeight, baseline, descent, availableHeight))
                {
                    return false;
                }

                continue;
            }

            var remainder = paragraph;
            while (remainder.Length > 0)
            {
                if (font.MeasureText(remainder) <= availableWidth)
                {
                    totalLines++;
                    if (!HeightFits(totalLines, lineHeight, baseline, descent, availableHeight))
                    {
                        return false;
                    }

                    break;
                }

                var fit = 0;
                var lastBreak = -1;
                for (var i = 0; i < remainder.Length; i++)
                {
                    if (font.MeasureText(remainder[..(i + 1)]) > availableWidth)
                    {
                        break;
                    }

                    fit = i + 1;
                    if (char.IsWhiteSpace(remainder[i]))
                    {
                        lastBreak = i + 1;
                    }
                }

                if (fit <= 0)
                {
                    return false;
                }

                var cut = lastBreak > 0 ? lastBreak : fit;
                var line = remainder[..cut].TrimEnd();
                if (line.Length == 0)
                {
                    line = remainder[..fit];
                    cut = line.Length;
                }

                totalLines++;
                if (!HeightFits(totalLines, lineHeight, baseline, descent, availableHeight))
                {
                    return false;
                }

                remainder = remainder[cut..].TrimStart(' ', '\t');
            }
        }

        return true;
    }

    private static bool HeightFits(
        int lineCount,
        double lineHeight,
        double baseline,
        double descent,
        double availableHeight)
    {
        var blockHeight = lineCount * lineHeight;
        var inkHeight = ((lineCount - 1) * lineHeight) + baseline + descent;
        return Math.Max(blockHeight, inkHeight) <= availableHeight;
    }

    internal static List<string> Wrap(string text, double maxWidth, SKFont font)
    {
        var lines = new List<string>();
        var paragraphs = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length == 0)
            {
                lines.Add(string.Empty);
                continue;
            }

            if (maxWidth <= 1 || font.MeasureText(paragraph) <= maxWidth)
            {
                lines.Add(paragraph);
                continue;
            }

            var remainder = paragraph;
            while (remainder.Length > 0)
            {
                if (font.MeasureText(remainder) <= maxWidth)
                {
                    lines.Add(remainder.TrimEnd());
                    break;
                }

                var fit = 0;
                var lastBreak = -1;
                for (var i = 0; i < remainder.Length; i++)
                {
                    if (font.MeasureText(remainder[..(i + 1)]) > maxWidth && i > 0)
                    {
                        break;
                    }

                    fit = i + 1;
                    if (char.IsWhiteSpace(remainder[i]))
                    {
                        lastBreak = i + 1;
                    }
                }

                if (fit <= 0)
                {
                    fit = 1;
                }

                var cut = lastBreak > 0 ? lastBreak : fit;
                var line = remainder[..cut].TrimEnd();
                if (line.Length == 0)
                {
                    line = remainder[..Math.Max(1, fit)];
                    cut = line.Length;
                }

                lines.Add(line);
                remainder = remainder[cut..].TrimStart(' ', '\t');
            }
        }

        return lines;
    }
}

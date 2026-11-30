using MyDrawVector.Core.Models;
using SkiaSharp;

namespace MyDrawVector.Core.Export;

public sealed class ExportTextLines
{
    public ExportTextLines(IReadOnlyList<string> lines, double lineHeight, double baseline)
    {
        Lines = lines;
        LineHeight = lineHeight;
        Baseline = baseline;
    }

    public IReadOnlyList<string> Lines { get; }

    public double LineHeight { get; }

    public double Baseline { get; }
}

public static class ExportTextLayout
{
    public static ExportTextLines Build(TextObject text)
    {
        var fontSize = Math.Clamp(text.FontSize, 6, 300);
        var lineHeight = Math.Max(1, fontSize * Math.Max(0.1, text.LineSpacing));
        var weight = text.FontWeight > 0 ? text.FontWeight : text.Bold ? 700 : 400;
        var typeface = ExportFontResolver.GetTypeface(text.FontFamily, weight, text.Italic);

        using var font = new SKFont(typeface, (float)fontSize);
        var metrics = font.Metrics;
        var baseline = Math.Max(fontSize * 0.8, -metrics.Ascent);
        var lines = Wrap(text.Text ?? string.Empty, Math.Max(1, text.Transform.Width), font);
        return new ExportTextLines(lines, lineHeight, baseline);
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

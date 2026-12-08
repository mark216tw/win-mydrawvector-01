using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Editing;

public static class SelectionPropertyService
{
    private const double Epsilon = 1e-4;

    public static SelectionPropertySummary Summarize(IReadOnlyList<SceneObject> selection)
    {
        if (selection.Count == 0)
        {
            return new SelectionPropertySummary { Count = 0 };
        }

        var allHaveFill = true;
        var allHaveStroke = true;
        var allHaveStrokeToggle = true;
        var allHaveCornerRadius = true;
        var allArePolygon = true;
        var allArePath = true;
        var allAreText = true;

        foreach (var item in selection)
        {
            var isShapeOrPolygon = item is ShapeObject or PolygonObject;
            allHaveFill &= isShapeOrPolygon;
            allHaveStrokeToggle &= isShapeOrPolygon;
            allHaveStroke &= isShapeOrPolygon || item is PathObject;
            allHaveCornerRadius &= item is ShapeObject { Kind: ShapeKind.RoundedRectangle };
            allArePolygon &= item is PolygonObject;
            allArePath &= item is PathObject;
            allAreText &= item is TextObject;
        }

        var opacity = AggregateDouble(selection, o => Math.Clamp(o.Opacity, 0, 1));

        PropertyState<string> fill = default;
        PropertyState<bool> isFilled = default;
        var anyFilled = false;
        if (allHaveFill)
        {
            fill = AggregateString(selection, GetFill);
            isFilled = AggregateBool(selection, GetIsFilled);
            anyFilled = selection.Any(GetIsFilled);
        }

        PropertyState<string> stroke = default;
        PropertyState<bool> isStroked = default;
        var anyStroked = false;
        PropertyState<double> strokeWidth = default;
        PropertyState<string> dash = default;
        if (allHaveStroke)
        {
            stroke = AggregateString(selection, GetStroke);
            strokeWidth = AggregateDouble(selection, GetStrokeWidth);
            dash = AggregateString(selection, GetDash);
            if (allHaveStrokeToggle)
            {
                isStroked = AggregateBool(selection, GetIsStroked);
                anyStroked = selection.Any(GetIsStroked);
            }
            else
            {
                isStroked = PropertyState<bool>.Uniform(true);
                anyStroked = true;
            }
        }

        PropertyState<double> cornerRadius = default;
        if (allHaveCornerRadius)
        {
            cornerRadius = AggregateDouble(selection, o => ((ShapeObject)o).CornerRadius);
        }

        PropertyState<double> polygonSmoothness = default;
        var hasSmoothPolygonVertices = false;
        if (allArePolygon)
        {
            polygonSmoothness = AggregateDouble(selection, o => Math.Clamp(((PolygonObject)o).Smoothness, 0, 1));
            hasSmoothPolygonVertices = selection.OfType<PolygonObject>().Any(p => p.Vertices.Any(v => v.IsSmooth));
        }

        PropertyState<string> fontFamily = default;
        PropertyState<double> fontSize = default;
        PropertyState<int> fontWeight = default;
        PropertyState<bool> bold = default;
        PropertyState<string> textColor = default;
        PropertyState<bool> italic = default;
        PropertyState<bool> underline = default;
        PropertyState<TextAlign> textAlign = default;
        PropertyState<double> lineSpacing = default;
        if (allAreText)
        {
            fontFamily = AggregateString(selection, o => ((TextObject)o).FontFamily);
            fontSize = AggregateDouble(selection, o => ((TextObject)o).FontSize);
            fontWeight = AggregateInt(selection, o => GetEffectiveFontWeight((TextObject)o));
            bold = AggregateBool(selection, o => GetEffectiveFontWeight((TextObject)o) >= 700);
            textColor = AggregateString(selection, o => ((TextObject)o).Color);
            italic = AggregateBool(selection, o => ((TextObject)o).Italic);
            underline = AggregateBool(selection, o => ((TextObject)o).Underline);
            textAlign = AggregateEnum(selection, o => ((TextObject)o).Align);
            lineSpacing = AggregateDouble(selection, o => ((TextObject)o).LineSpacing);
        }

        return new SelectionPropertySummary
        {
            Count = selection.Count,
            HasCommonFill = allHaveFill,
            HasCommonStroke = allHaveStroke,
            HasCommonStrokeToggle = allHaveStrokeToggle,
            HasCommonCornerRadius = allHaveCornerRadius,
            HasCommonPolygon = allArePolygon,
            HasSmoothPolygonVertices = hasSmoothPolygonVertices,
            HasCommonPathOnly = allArePath,
            HasCommonText = allAreText,
            IsSingleImage = selection.Count == 1 && selection[0] is ImageObject,
            Opacity = opacity,
            Fill = fill,
            IsFilled = isFilled,
            AnyFilled = anyFilled,
            Stroke = stroke,
            IsStroked = isStroked,
            AnyStroked = anyStroked,
            StrokeWidth = strokeWidth,
            Dash = dash,
            CornerRadius = cornerRadius,
            PolygonSmoothness = polygonSmoothness,
            FontFamily = fontFamily,
            FontSize = fontSize,
            FontWeight = fontWeight,
            Bold = bold,
            TextColor = textColor,
            Italic = italic,
            Underline = underline,
            TextAlign = textAlign,
            LineSpacing = lineSpacing,
        };
    }

    public static int GetEffectiveFontWeight(TextObject text)
    {
        if (text.FontWeight is >= 100 and <= 900)
        {
            return text.FontWeight;
        }

        return text.Bold ? 700 : 400;
    }

    public static bool ApplyOpacity(
        IReadOnlyList<SceneObject> selection,
        double opacity,
        Action? onBeforeFirstChange = null)
    {
        var clamped = Math.Clamp(opacity, 0, 1);
        var changed = false;
        foreach (var item in selection)
        {
            if (Math.Abs(item.Opacity - clamped) > Epsilon)
            {
                NotifyOnce(ref changed, onBeforeFirstChange);
                item.Opacity = clamped;
            }
        }

        return changed;
    }

    public static bool ApplyFillColor(
        IReadOnlyList<SceneObject> selection,
        string hexColor,
        bool hasAlpha,
        Action? onBeforeFirstChange = null)
    {
        var changed = false;
        foreach (var item in selection)
        {
            if (item is ShapeObject shape)
            {
                if (!string.Equals(shape.Fill, hexColor, StringComparison.OrdinalIgnoreCase) || shape.IsFilled != hasAlpha)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    shape.Fill = hexColor;
                    shape.IsFilled = hasAlpha;
                }
            }
            else if (item is PolygonObject polygon)
            {
                if (!string.Equals(polygon.Fill, hexColor, StringComparison.OrdinalIgnoreCase) || polygon.IsFilled != hasAlpha)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    polygon.Fill = hexColor;
                    polygon.IsFilled = hasAlpha;
                }
            }
        }

        return changed;
    }

    public static bool ApplyFillEnabled(
        IReadOnlyList<SceneObject> selection,
        bool enabled,
        Func<SceneObject, string> fallbackFillProvider,
        Action? onBeforeFirstChange = null)
    {
        var changed = false;
        foreach (var item in selection)
        {
            if (item is ShapeObject shape)
            {
                if (shape.IsFilled != enabled)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    shape.IsFilled = enabled;
                    if (enabled && IsTransparentHex(shape.Fill))
                    {
                        var fallback = fallbackFillProvider(shape);
                        shape.Fill = !IsTransparentHex(fallback) ? fallback : "#FF4F9CFF";
                    }
                }
            }
            else if (item is PolygonObject polygon)
            {
                if (polygon.IsFilled != enabled)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    polygon.IsFilled = enabled;
                    if (enabled && IsTransparentHex(polygon.Fill))
                    {
                        var fallback = fallbackFillProvider(polygon);
                        polygon.Fill = !IsTransparentHex(fallback) ? fallback : "#FF4F9CFF";
                    }
                }
            }
        }

        return changed;
    }

    public static bool ApplyStrokeColor(
        IReadOnlyList<SceneObject> selection,
        string hexColor,
        bool hasAlpha,
        Action? onBeforeFirstChange = null)
    {
        var changed = false;
        foreach (var item in selection)
        {
            if (item is ShapeObject shape)
            {
                var isStroked = hasAlpha && shape.StrokeWidth > 0;
                if (!string.Equals(shape.Stroke, hexColor, StringComparison.OrdinalIgnoreCase) || shape.IsStroked != isStroked)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    shape.Stroke = hexColor;
                    shape.IsStroked = isStroked;
                }
            }
            else if (item is PolygonObject polygon)
            {
                var isStroked = hasAlpha && polygon.StrokeWidth > 0;
                if (!string.Equals(polygon.Stroke, hexColor, StringComparison.OrdinalIgnoreCase) || polygon.IsStroked != isStroked)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    polygon.Stroke = hexColor;
                    polygon.IsStroked = isStroked;
                }
            }
            else if (item is PathObject path)
            {
                if (!string.Equals(path.Stroke, hexColor, StringComparison.OrdinalIgnoreCase))
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    path.Stroke = hexColor;
                }
            }
        }

        return changed;
    }

    public static bool ApplyStrokeEnabled(
        IReadOnlyList<SceneObject> selection,
        bool enabled,
        Func<SceneObject, string> fallbackStrokeProvider,
        Action? onBeforeFirstChange = null)
    {
        var changed = false;
        foreach (var item in selection)
        {
            if (item is ShapeObject shape)
            {
                if (shape.IsStroked != enabled)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    shape.IsStroked = enabled;
                    if (enabled)
                    {
                        if (IsTransparentHex(shape.Stroke))
                        {
                            var fallback = fallbackStrokeProvider(shape);
                            shape.Stroke = !IsTransparentHex(fallback) ? fallback : "#FF1F2937";
                        }

                        if (shape.StrokeWidth <= 0)
                        {
                            shape.StrokeWidth = 2;
                        }
                    }
                }
            }
            else if (item is PolygonObject polygon)
            {
                if (polygon.IsStroked != enabled)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    polygon.IsStroked = enabled;
                    if (enabled)
                    {
                        if (IsTransparentHex(polygon.Stroke))
                        {
                            var fallback = fallbackStrokeProvider(polygon);
                            polygon.Stroke = !IsTransparentHex(fallback) ? fallback : "#FF1F2937";
                        }

                        if (polygon.StrokeWidth <= 0)
                        {
                            polygon.StrokeWidth = 2;
                        }
                    }
                }
            }
        }

        return changed;
    }

    public static bool ApplyStrokeWidth(
        IReadOnlyList<SceneObject> selection,
        double width,
        Action? onBeforeFirstChange = null)
    {
        var clamped = Math.Clamp(width, 0, 50);
        var changed = false;
        foreach (var item in selection)
        {
            if (item is ShapeObject shape)
            {
                var isStroked = clamped > 0;
                if (Math.Abs(shape.StrokeWidth - clamped) > Epsilon || shape.IsStroked != isStroked)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    shape.StrokeWidth = clamped;
                    shape.IsStroked = isStroked;
                }
            }
            else if (item is PolygonObject polygon)
            {
                var isStroked = clamped > 0;
                if (Math.Abs(polygon.StrokeWidth - clamped) > Epsilon || polygon.IsStroked != isStroked)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    polygon.StrokeWidth = clamped;
                    polygon.IsStroked = isStroked;
                }
            }
            else if (item is PathObject path)
            {
                var pathWidth = Math.Clamp(width, 1, 50);
                if (Math.Abs(path.StrokeWidth - pathWidth) > Epsilon)
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    path.StrokeWidth = pathWidth;
                }
            }
        }

        return changed;
    }

    public static bool ApplyDash(
        IReadOnlyList<SceneObject> selection,
        string dash,
        Action? onBeforeFirstChange = null)
    {
        var changed = false;
        foreach (var item in selection)
        {
            if (item is ShapeObject shape)
            {
                if (!string.Equals(shape.Dash, dash, StringComparison.Ordinal))
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    shape.Dash = dash;
                }
            }
            else if (item is PolygonObject polygon)
            {
                if (!string.Equals(polygon.Dash, dash, StringComparison.Ordinal))
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    polygon.Dash = dash;
                }
            }
            else if (item is PathObject path)
            {
                if (!string.Equals(path.Dash, dash, StringComparison.Ordinal))
                {
                    NotifyOnce(ref changed, onBeforeFirstChange);
                    path.Dash = dash;
                }
            }
        }

        return changed;
    }

    public static bool ApplyCornerRadius(
        IReadOnlyList<SceneObject> selection,
        double cornerRadius,
        Action? onBeforeFirstChange = null)
    {
        var clamped = Math.Max(0, cornerRadius);
        var changed = false;
        foreach (var item in selection)
        {
            if (item is ShapeObject { Kind: ShapeKind.RoundedRectangle } shape &&
                Math.Abs(shape.CornerRadius - clamped) > Epsilon)
            {
                NotifyOnce(ref changed, onBeforeFirstChange);
                shape.CornerRadius = clamped;
            }
        }

        return changed;
    }

    public static bool ApplyPolygonSmoothness(
        IReadOnlyList<SceneObject> selection,
        double smoothness,
        Action? onBeforeFirstChange = null)
    {
        var clamped = Math.Clamp(smoothness, 0, 1);
        var changed = false;
        foreach (var item in selection)
        {
            if (item is PolygonObject polygon && Math.Abs(polygon.Smoothness - clamped) > Epsilon)
            {
                NotifyOnce(ref changed, onBeforeFirstChange);
                polygon.Smoothness = clamped;
            }
        }

        return changed;
    }

    public static bool ApplyPolygonVerticesSmooth(
        IReadOnlyList<SceneObject> selection,
        bool smooth,
        Action? onBeforeFirstChange = null)
    {
        var changed = false;
        foreach (var item in selection)
        {
            if (item is PolygonObject polygon)
            {
                foreach (var vertex in polygon.Vertices)
                {
                    if (vertex.IsSmooth != smooth)
                    {
                        NotifyOnce(ref changed, onBeforeFirstChange);
                        vertex.IsSmooth = smooth;
                    }
                }
            }
        }

        return changed;
    }

    public static bool ApplyFontFamily(
        IReadOnlyList<SceneObject> selection,
        string fontFamily,
        Action? onBeforeFirstChange = null) =>
        ApplyTo<TextObject>(
            selection,
            text => !string.Equals(text.FontFamily, fontFamily, StringComparison.Ordinal),
            text => text.FontFamily = fontFamily,
            onBeforeFirstChange);

    public static bool ApplyFontSize(
        IReadOnlyList<SceneObject> selection,
        double fontSize,
        Action? onBeforeFirstChange = null)
    {
        var clamped = Math.Clamp(fontSize, TextObject.MinFontSize, TextObject.MaxFontSize);
        return ApplyTo<TextObject>(
            selection,
            text => Math.Abs(text.FontSize - clamped) > Epsilon,
            text => text.FontSize = clamped,
            onBeforeFirstChange);
    }

    public static bool ApplyFontWeight(
        IReadOnlyList<SceneObject> selection,
        int weight,
        Action? onBeforeFirstChange = null) =>
        ApplyTo<TextObject>(
            selection,
            text => GetEffectiveFontWeight(text) != weight,
            text =>
            {
                text.FontWeight = weight;
                text.Bold = weight >= 700;
            },
            onBeforeFirstChange);

    public static bool ApplyTextColor(
        IReadOnlyList<SceneObject> selection,
        string hexColor,
        Action? onBeforeFirstChange = null) =>
        ApplyTo<TextObject>(
            selection,
            text => !string.Equals(text.Color, hexColor, StringComparison.OrdinalIgnoreCase),
            text => text.Color = hexColor,
            onBeforeFirstChange);

    public static bool ApplyItalic(
        IReadOnlyList<SceneObject> selection,
        bool italic,
        Action? onBeforeFirstChange = null) =>
        ApplyTo<TextObject>(
            selection,
            text => text.Italic != italic,
            text => text.Italic = italic,
            onBeforeFirstChange);

    public static bool ApplyUnderline(
        IReadOnlyList<SceneObject> selection,
        bool underline,
        Action? onBeforeFirstChange = null) =>
        ApplyTo<TextObject>(
            selection,
            text => text.Underline != underline,
            text => text.Underline = underline,
            onBeforeFirstChange);

    public static bool ApplyTextAlign(
        IReadOnlyList<SceneObject> selection,
        TextAlign align,
        Action? onBeforeFirstChange = null) =>
        ApplyTo<TextObject>(
            selection,
            text => text.Align != align,
            text => text.Align = align,
            onBeforeFirstChange);

    public static bool ApplyLineSpacing(
        IReadOnlyList<SceneObject> selection,
        double lineSpacing,
        Action? onBeforeFirstChange = null)
    {
        var clamped = Math.Clamp(lineSpacing, 0.8, 3);
        return ApplyTo<TextObject>(
            selection,
            text => Math.Abs(text.LineSpacing - clamped) > Epsilon,
            text => text.LineSpacing = clamped,
            onBeforeFirstChange);
    }

    private static bool ApplyTo<TObject>(
        IReadOnlyList<SceneObject> selection,
        Func<TObject, bool> needsChange,
        Action<TObject> apply,
        Action? onBeforeFirstChange)
        where TObject : SceneObject
    {
        var changed = false;
        foreach (var item in selection)
        {
            if (item is TObject typed && needsChange(typed))
            {
                NotifyOnce(ref changed, onBeforeFirstChange);
                apply(typed);
            }
        }

        return changed;
    }

    private static void NotifyOnce(ref bool changed, Action? onBeforeFirstChange)
    {
        if (!changed)
        {
            changed = true;
            onBeforeFirstChange?.Invoke();
        }
    }

    private static string GetFill(SceneObject obj) => obj switch
    {
        ShapeObject shape => shape.Fill,
        PolygonObject polygon => polygon.Fill,
        _ => string.Empty,
    };

    private static bool GetIsFilled(SceneObject obj) => obj switch
    {
        ShapeObject shape => shape.IsFilled,
        PolygonObject polygon => polygon.IsFilled,
        _ => false,
    };

    private static string GetStroke(SceneObject obj) => obj switch
    {
        ShapeObject shape => shape.Stroke,
        PolygonObject polygon => polygon.Stroke,
        PathObject path => path.Stroke,
        _ => string.Empty,
    };

    private static bool GetIsStroked(SceneObject obj) => obj switch
    {
        ShapeObject shape => shape.IsStroked,
        PolygonObject polygon => polygon.IsStroked,
        PathObject => true,
        _ => false,
    };

    private static double GetStrokeWidth(SceneObject obj) => obj switch
    {
        ShapeObject shape => shape.StrokeWidth,
        PolygonObject polygon => polygon.StrokeWidth,
        PathObject path => path.StrokeWidth,
        _ => 0,
    };

    private static string GetDash(SceneObject obj) => obj switch
    {
        ShapeObject shape => shape.Dash,
        PolygonObject polygon => polygon.Dash,
        PathObject path => path.Dash,
        _ => "solid",
    };

    private static PropertyState<T> Aggregate<T>(
        IReadOnlyList<SceneObject> items,
        Func<SceneObject, T> selector,
        Func<T, T, bool> equals)
    {
        var first = selector(items[0]);
        for (var i = 1; i < items.Count; i++)
        {
            var current = selector(items[i]);
            if (!equals(current, first))
            {
                return PropertyState<T>.Mixed(first, current);
            }
        }

        return PropertyState<T>.Uniform(first);
    }

    private static PropertyState<double> AggregateDouble(IReadOnlyList<SceneObject> items, Func<SceneObject, double> selector) =>
        Aggregate(items, selector, (a, b) => Math.Abs(a - b) <= Epsilon);

    private static PropertyState<int> AggregateInt(IReadOnlyList<SceneObject> items, Func<SceneObject, int> selector) =>
        Aggregate(items, selector, (a, b) => a == b);

    private static PropertyState<bool> AggregateBool(IReadOnlyList<SceneObject> items, Func<SceneObject, bool> selector) =>
        Aggregate(items, selector, (a, b) => a == b);

    private static PropertyState<string> AggregateString(IReadOnlyList<SceneObject> items, Func<SceneObject, string> selector) =>
        Aggregate(items, selector, (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));

    private static PropertyState<TEnum> AggregateEnum<TEnum>(IReadOnlyList<SceneObject> items, Func<SceneObject, TEnum> selector)
        where TEnum : struct, Enum =>
        Aggregate(items, selector, EqualityComparer<TEnum>.Default.Equals);

    private static bool IsTransparentHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return true;
        }

        var trimmed = hex.Trim();
        if (trimmed.StartsWith('#'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Length == 8 &&
            byte.TryParse(trimmed[..2], System.Globalization.NumberStyles.HexNumber, null, out var alpha))
        {
            return alpha == 0;
        }

        return false;
    }
}

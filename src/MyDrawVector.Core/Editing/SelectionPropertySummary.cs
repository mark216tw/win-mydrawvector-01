using MyDrawVector.Core.Models;

namespace MyDrawVector.Core.Editing;

public sealed class SelectionPropertySummary
{
    public int Count { get; init; }

    public bool HasSelection => Count > 0;

    public bool IsMultiSelection => Count > 1;

    public bool HasCommonFill { get; init; }

    public bool HasCommonStroke { get; init; }

    public bool HasCommonStrokeToggle { get; init; }

    public bool HasCommonCornerRadius { get; init; }

    public bool HasCommonPolygon { get; init; }

    public bool HasSmoothPolygonVertices { get; init; }

    public bool HasCommonPathOnly { get; init; }

    public bool HasCommonText { get; init; }

    public bool IsSingleImage { get; init; }

    public PropertyState<double> Opacity { get; init; }

    public PropertyState<string> Fill { get; init; }

    public PropertyState<bool> IsFilled { get; init; }

    public bool AnyFilled { get; init; }

    public PropertyState<string> Stroke { get; init; }

    public PropertyState<bool> IsStroked { get; init; }

    public bool AnyStroked { get; init; }

    public PropertyState<double> StrokeWidth { get; init; }

    public PropertyState<string> Dash { get; init; }

    public PropertyState<double> CornerRadius { get; init; }

    public PropertyState<double> PolygonSmoothness { get; init; }

    public PropertyState<string> FontFamily { get; init; }

    public PropertyState<double> FontSize { get; init; }

    public PropertyState<int> FontWeight { get; init; }

    public PropertyState<bool> Bold { get; init; }

    public PropertyState<string> TextColor { get; init; }

    public PropertyState<bool> Italic { get; init; }

    public PropertyState<bool> Underline { get; init; }

    public PropertyState<TextAlign> TextAlign { get; init; }

    public PropertyState<double> LineSpacing { get; init; }
}

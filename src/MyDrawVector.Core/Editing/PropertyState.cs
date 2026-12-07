namespace MyDrawVector.Core.Editing;

public readonly record struct PropertyState<T>(T Value, bool IsMixed, T? SecondaryValue = default)
{
    public static PropertyState<T> Uniform(T value) => new(value, false);

    public static PropertyState<T> Mixed(T firstValue, T? secondaryValue = default) =>
        new(firstValue, true, secondaryValue);
}

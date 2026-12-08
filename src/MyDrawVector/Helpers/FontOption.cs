namespace MyDrawVector.Helpers;

public sealed record FontOption(string FamilyName, string DisplayName)
{
    public static string GetDisplayName(string familyName)
    {
        if (string.Equals(familyName, "Microsoft JhengHei", StringComparison.OrdinalIgnoreCase))
        {
            return "微軟正黑";
        }

        return familyName;
    }

    public override string ToString() => DisplayName;
}

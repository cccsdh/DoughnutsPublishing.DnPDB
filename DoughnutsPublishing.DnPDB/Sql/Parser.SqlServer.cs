namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What SQL Server writes differently (T-SQL), turned into the same tree as ISO SQL.</summary>
internal sealed partial class Parser
{
    /// <summary>Whether a collation such as Latin1_General_CS_AS compares with regard to case.</summary>
    private static bool IsExact(string collation, int position)
    {
        var parts = collation.ToUpperInvariant().Split('_');
        if (parts.Contains("CS") || parts.Contains("BIN") || parts.Contains("BIN2")) return true;
        return parts.Contains("CI") || collation.Equals("DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase) ? false : throw Err.Make("42704", $"There is no collation {collation}.", position);
    }
}

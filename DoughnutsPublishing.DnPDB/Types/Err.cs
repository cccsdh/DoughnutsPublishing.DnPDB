namespace DoughnutsPublishing.DnPDB.Engine;

internal static class Err
{
    public static DnpDbException Make(string state, string message, int position = -1) => new(state, message, position);
    public static DnpDbException Syntax(string message, int position) => new("42601", message, position);
    public static DnpDbException Unsupported(string what, int position = -1) => new("0A000", $"{what} is not supported.", position);
    public static DnpDbException Internal(string message) => new("XX000", message, -1);
}

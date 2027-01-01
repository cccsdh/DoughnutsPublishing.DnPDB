namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The tables of Firebird that describe the database.</summary>
internal static class FirebirdCatalog
{
    public static Information? Find(string schema, string name) => All.GetValueOrDefault(name);

    private static readonly Dictionary<string, Information> All = new[]
    {
        new Information("RDB$DATABASE", [new("RDB$DESCRIPTION", SqlType.Clob), new("RDB$RELATION_ID", SqlType.SmallInt), new("RDB$SECURITY_CLASS", new SqlType(SqlTypeCode.Char, 63)), new("RDB$CHARACTER_SET_NAME", new SqlType(SqlTypeCode.Char, 63)),
                new("RDB$LINGER", SqlType.Integer), new("RDB$SQL_SECURITY", SqlType.Boolean)],
            c => [[SqlValue.Null, SqlValue.Int(128), SqlValue.Null, c.Session.Dialect.String("UTF8".PadRight(63)), SqlValue.Null, SqlValue.Null]])
    }.ToDictionary(v => v.Name);
}

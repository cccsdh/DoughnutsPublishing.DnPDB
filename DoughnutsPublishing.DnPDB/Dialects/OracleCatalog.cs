namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>DUAL and the views of the data dictionary.</summary>
internal static class OracleCatalog
{
    private static readonly Information Dual = new("DUAL", [new Col("DUMMY", new SqlType(SqlTypeCode.VarChar, 1))], _ => [[SqlValue.Str("X")]]);

    public static Information? Find(string schema, string name) => name == "DUAL" ? Dual : null;
}

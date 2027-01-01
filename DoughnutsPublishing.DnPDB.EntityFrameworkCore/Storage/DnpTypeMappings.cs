using System.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

// Mappings whose SQL literals differ from EF's defaults

internal sealed class DnpBoolTypeMapping : BoolTypeMapping
{
    public DnpBoolTypeMapping(string storeType) : base(storeType, System.Data.DbType.Boolean) { }
    private DnpBoolTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new DnpBoolTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => (bool)value ? "TRUE" : "FALSE";
}

internal sealed class DnpGuidTypeMapping : GuidTypeMapping
{
    public DnpGuidTypeMapping(string storeType) : base(storeType, System.Data.DbType.Guid) { }
    private DnpGuidTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new DnpGuidTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "UUID '{0}'";
}

internal sealed class DnpDateTimeTypeMapping : DateTimeTypeMapping
{
    public DnpDateTimeTypeMapping(string storeType) : base(storeType, System.Data.DbType.DateTime2) { }
    private DnpDateTimeTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new DnpDateTimeTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "TIMESTAMP '{0:yyyy-MM-dd HH:mm:ss.fffffff}'";
}

internal sealed class DnpDateTimeOffsetTypeMapping : DateTimeOffsetTypeMapping
{
    // In DuckDB the literal of TIMESTAMP has no offset
    private readonly bool _named;

    public DnpDateTimeOffsetTypeMapping(string storeType, bool named = false) : base(storeType, System.Data.DbType.DateTimeOffset) => _named = named;
    private DnpDateTimeOffsetTypeMapping(RelationalTypeMappingParameters parameters, bool named) : base(parameters) => _named = named;
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new DnpDateTimeOffsetTypeMapping(parameters, _named);
    protected override string SqlLiteralFormatString => (_named ? "TIMESTAMPTZ" : "TIMESTAMP") + " '{0:yyyy-MM-dd HH:mm:ss.fffffffzzz}'";
}

internal sealed class DnpTimeSpanTypeMapping : TimeSpanTypeMapping
{
    // No DbType: DbType.Time is a time of day
    public DnpTimeSpanTypeMapping(string storeType) : base(storeType, null) { }
    private DnpTimeSpanTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new DnpTimeSpanTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => (TimeSpan)value is var t && t < TimeSpan.Zero
        ? $"INTERVAL '-{t:d\\ hh\\:mm\\:ss\\.fffffff}' DAY(8) TO SECOND(7)" : $"INTERVAL '{t:d\\ hh\\:mm\\:ss\\.fffffff}' DAY(8) TO SECOND(7)";
}

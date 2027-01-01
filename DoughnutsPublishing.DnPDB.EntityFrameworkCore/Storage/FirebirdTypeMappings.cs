using System.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

/// <summary>.NET types and the types of Firebird that store them, as Firebird's own provider chooses them.</summary>
internal static class FirebirdTypes
{
    // What a key without a length gets, and the longest that a VARCHAR can be
    private const int LongestKey = 256, Longest = 8191;

    private static readonly RelationalTypeMapping
        Bool = new DnpBoolTypeMapping("BOOLEAN"),
        SByte = new SByteTypeMapping("SMALLINT", DbType.SByte),
        Byte = new ByteTypeMapping("SMALLINT", DbType.Byte),
        Short = new ShortTypeMapping("SMALLINT", DbType.Int16),
        UShort = new UShortTypeMapping("INTEGER", DbType.UInt16),
        Int = new IntTypeMapping("INTEGER", DbType.Int32),
        UInt = new UIntTypeMapping("BIGINT", DbType.UInt32),
        Long = new LongTypeMapping("BIGINT", DbType.Int64),
        ULong = new ULongTypeMapping("NUMERIC(20,0)", DbType.UInt64),
        Float = new FloatTypeMapping("FLOAT", DbType.Single),
        Double = new FirebirdDoubleTypeMapping("DOUBLE PRECISION"),
        Decimal = new DecimalTypeMapping("DECIMAL(18,2)", DbType.Decimal, 18, 2),
        Char = new CharTypeMapping("VARCHAR(1)", DbType.String),
        Text = new StringTypeMapping("BLOB SUB_TYPE TEXT", DbType.String),
        Bytes = new ByteArrayTypeMapping("BLOB SUB_TYPE BINARY", DbType.Binary),
        Uuid = new FirebirdGuidTypeMapping("CHAR(16) CHARACTER SET OCTETS"),
        Timestamp = new FirebirdDateTimeTypeMapping("TIMESTAMP"),
        TimestampTz = new FirebirdDateTimeOffsetTypeMapping("TIMESTAMP WITH TIME ZONE"),
        Date = new DateOnlyTypeMapping("DATE", DbType.Date),
        Time = new FirebirdTimeTypeMapping("TIME"),
        Span = new FirebirdTimeSpanTypeMapping("TIME");

    private static readonly Dictionary<Type, RelationalTypeMapping> ByClrType = new[]
    {
        Bool, SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Float, Double, Decimal, Char, Uuid, Timestamp, TimestampTz, Date, Time, Span
    }.ToDictionary(m => m.ClrType);

    private static readonly Dictionary<string, RelationalTypeMapping[]> ByStoreType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOLEAN"] = [Bool], ["SMALLINT"] = [Short, Byte, SByte], ["INTEGER"] = [Int, UShort], ["INT"] = [Int, UShort], ["BIGINT"] = [Long, UInt], ["INT128"] = [Decimal, ULong, Long],
        ["NUMERIC"] = [Decimal, ULong], ["DECIMAL"] = [Decimal, ULong], ["DECFLOAT"] = [Decimal], ["FLOAT"] = [Float, Double], ["REAL"] = [Float], ["DOUBLE PRECISION"] = [Double],
        ["DATE"] = [Date, Timestamp], ["TIME"] = [Time, Span], ["TIMESTAMP"] = [Timestamp], ["TIMESTAMP WITH TIME ZONE"] = [TimestampTz],
        ["VARCHAR"] = [Text, Char], ["CHARACTER VARYING"] = [Text, Char], ["CHAR"] = [Text, Char], ["CHARACTER"] = [Text, Char], ["BINARY"] = [Bytes, Uuid], ["VARBINARY"] = [Bytes], ["BINARY VARYING"] = [Bytes]
    };

    public static RelationalTypeMapping? Find(in RelationalTypeMappingInfo info)
    {
        var clr = info.ClrType;
        if (info.StoreTypeName is { } store)
        {
            var (open, close) = (store.IndexOf('('), store.IndexOf(')'));
            var name = (open < 0 || close < open ? store : store[..open].TrimEnd() + store[(close + 1)..]).Trim().ToUpperInvariant();
            var octets = name.EndsWith("CHARACTER SET OCTETS", StringComparison.Ordinal);
            if (name.IndexOf(" CHARACTER SET ", StringComparison.Ordinal) is > 0 and var set) name = name[..set];
            var candidates = octets || name == "BINARY" ? [Bytes, Uuid] : name.StartsWith("BLOB", StringComparison.Ordinal) ? name.Contains("TEXT") || name.EndsWith(" 1", StringComparison.Ordinal) ? [Text] : [Bytes] : ByStoreType.GetValueOrDefault(name);
            if (candidates == null) return null;
            var found = clr != null ? candidates.FirstOrDefault(m => m.ClrType == clr) : candidates.Length == 2 && candidates[1] == Uuid && !name.StartsWith("VAR", StringComparison.Ordinal) && store.Contains("(16)") ? Uuid : candidates[0];
            return found?.WithStoreTypeAndSize(store, info.Size);
        }
        if (clr == null) return null;
        if (clr == typeof(string))
        {
            var size = info.Size ?? (info.IsKeyOrIndex ? LongestKey : null);
            return size is { } n and <= Longest ? Text.WithStoreTypeAndSize($"VARCHAR({n})", info.Size) : Text;
        }
        if (clr == typeof(byte[]))
        {
            var size = info.Size ?? (info.IsRowVersion == true ? 8 : info.IsKeyOrIndex ? LongestKey : null);
            return size is { } n and <= 32765 ? Bytes.WithStoreTypeAndSize($"VARCHAR({n}) CHARACTER SET OCTETS", size) : Bytes;
        }
        if (clr == typeof(decimal) && (info.Precision ?? info.Scale) != null)
        {
            var (precision, scale) = (info.Precision ?? 18, info.Scale ?? 2);
            return Decimal.WithPrecisionAndScale(precision, scale).WithStoreTypeAndSize($"DECIMAL({precision},{scale})", null);
        }
        return ByClrType.GetValueOrDefault(clr);
    }

    /// <summary>What CAST calls the type of a value: without a length or decimals that would cut it.</summary>
    public static string InCast(RelationalTypeMapping mapping)
    {
        var type = mapping.Converter?.ProviderClrType ?? mapping.ClrType;
        return type == typeof(decimal) ? "DECFLOAT" : type == typeof(string) && mapping.Size == null ? $"VARCHAR({Longest})" : mapping.StoreType;
    }
}

/// <summary>Firebird has no type for a Guid, so it is its 16 bytes, in the order in which they are written.</summary>
internal sealed class FirebirdGuidTypeMapping : GuidTypeMapping
{
    public FirebirdGuidTypeMapping(string storeType) : base(storeType, System.Data.DbType.Guid) { }
    private FirebirdGuidTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new FirebirdGuidTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "CHAR_TO_UUID('{0}')";
}

internal sealed class FirebirdDoubleTypeMapping : DoubleTypeMapping
{
    public FirebirdDoubleTypeMapping(string storeType) : base(storeType, System.Data.DbType.Double) { }
    private FirebirdDoubleTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new FirebirdDoubleTypeMapping(parameters);
    // Without the exponent it would be a NUMERIC, whose quotients and averages have few decimals
    protected override string GenerateNonNullSqlLiteral(object value) => base.GenerateNonNullSqlLiteral(value) is var s && s.Contains('E') ? s : s + "E0";
}

internal sealed class FirebirdDateTimeTypeMapping : DateTimeTypeMapping
{
    public FirebirdDateTimeTypeMapping(string storeType) : base(storeType, System.Data.DbType.DateTime2) { }
    private FirebirdDateTimeTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new FirebirdDateTimeTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "TIMESTAMP '{0:yyyy-MM-dd HH:mm:ss.ffff}'";
}

internal sealed class FirebirdDateTimeOffsetTypeMapping : DateTimeOffsetTypeMapping
{
    public FirebirdDateTimeOffsetTypeMapping(string storeType) : base(storeType, System.Data.DbType.DateTimeOffset) { }
    private FirebirdDateTimeOffsetTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new FirebirdDateTimeOffsetTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "TIMESTAMP '{0:yyyy-MM-dd HH:mm:ss.ffff zzz}'";
}

internal sealed class FirebirdTimeTypeMapping : TimeOnlyTypeMapping
{
    public FirebirdTimeTypeMapping(string storeType) : base(storeType, System.Data.DbType.Time) { }
    private FirebirdTimeTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new FirebirdTimeTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => FormattableString.Invariant($"TIME '{(TimeOnly)value:HH\\:mm\\:ss\\.ffff}'");
}

internal sealed class FirebirdTimeSpanTypeMapping : TimeSpanTypeMapping
{
    public FirebirdTimeSpanTypeMapping(string storeType) : base(storeType, System.Data.DbType.Time) { }
    private FirebirdTimeSpanTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new FirebirdTimeSpanTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => (TimeSpan)value is var t && (t < TimeSpan.Zero || t.Days > 0)
        ? throw new NotSupportedException($"A TimeSpan is a time of day in Firebird, and {t} is none.") : $"TIME '{t:hh\\:mm\\:ss\\.ffff}'";
}

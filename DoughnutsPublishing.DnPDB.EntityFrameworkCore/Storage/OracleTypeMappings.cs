using System.Data;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

/// <summary>.NET types and the types of Oracle that store them, as Oracle's own provider chooses them.</summary>
internal static class OracleTypes
{
    // What a text or key without a length gets
    private const int Longest = 2000, LongestKey = 450;

    private static readonly RelationalTypeMapping
        Bool = new DnpBoolTypeMapping("BOOLEAN"),
        SByte = new SByteTypeMapping("NUMBER(3)", DbType.SByte),
        Byte = new ByteTypeMapping("NUMBER(3)", DbType.Byte),
        Short = new ShortTypeMapping("NUMBER(5)", DbType.Int16),
        UShort = new UShortTypeMapping("NUMBER(5)", DbType.UInt16),
        Int = new IntTypeMapping("NUMBER(10)", DbType.Int32),
        UInt = new UIntTypeMapping("NUMBER(10)", DbType.UInt32),
        Long = new LongTypeMapping("NUMBER(19)", DbType.Int64),
        ULong = new ULongTypeMapping("NUMBER(20)", DbType.UInt64),
        Float = new OracleFloatTypeMapping("BINARY_FLOAT"),
        Double = new OracleDoubleTypeMapping("BINARY_DOUBLE"),
        Decimal = new DecimalTypeMapping("DECIMAL(18,2)", DbType.Decimal, 18, 2),
        Char = new CharTypeMapping("NVARCHAR2(1)", DbType.String),
        Text = new StringTypeMapping("NVARCHAR2(2000)", DbType.String),
        Bytes = new OracleBytesTypeMapping("BLOB"),
        Uuid = new OracleGuidTypeMapping("RAW(16)"),
        Timestamp = new DnpDateTimeTypeMapping("TIMESTAMP(7)"),
        Offset = new DnpDateTimeOffsetTypeMapping("TIMESTAMP(7) WITH TIME ZONE"),
        Date = new DateOnlyTypeMapping("DATE", DbType.Date),
        Time = new OracleTimeTypeMapping("INTERVAL DAY(8) TO SECOND(7)"),
        Span = new DnpTimeSpanTypeMapping("INTERVAL DAY(8) TO SECOND(7)");

    private static readonly Dictionary<Type, RelationalTypeMapping> ByClrType = new[]
    {
        Bool, SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Float, Double, Decimal, Char, Uuid, Timestamp, Offset, Date, Time, Span
    }.ToDictionary(m => m.ClrType);

    /// <summary>A bool in a column of numbers, as before version 23.</summary>
    private static readonly RelationalTypeMapping BoolAsNumber = (RelationalTypeMapping)new IntTypeMapping("NUMBER(1)", DbType.Int32).WithComposedConverter(new BoolToZeroOneConverter<int>());

    private static readonly Dictionary<string, RelationalTypeMapping[]> ByStoreType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOLEAN"] = [Bool], ["BINARY_FLOAT"] = [Float], ["REAL"] = [Decimal, Float], ["BINARY_DOUBLE"] = [Double], ["FLOAT"] = [Decimal, Double, Float], ["DOUBLE PRECISION"] = [Decimal, Double],
        ["CHAR"] = [Text, Char], ["NCHAR"] = [Text, Char], ["VARCHAR"] = [Text, Char], ["VARCHAR2"] = [Text, Char], ["NVARCHAR2"] = [Text, Char], ["CLOB"] = [Text], ["NCLOB"] = [Text], ["LONG"] = [Text], ["JSON"] = [Text],
        ["ROWID"] = [Text], ["UROWID"] = [Text], ["RAW"] = [Bytes, Uuid], ["BLOB"] = [Bytes], ["LONG RAW"] = [Bytes],
        ["DATE"] = [Timestamp, Date], ["TIMESTAMP"] = [Timestamp], ["TIMESTAMP WITH TIME ZONE"] = [Offset], ["TIMESTAMP WITH LOCAL TIME ZONE"] = [Timestamp, Offset]
    };

    // What a number without decimals can be, the first for a model that is made from a database
    private static RelationalTypeMapping[] Numbers(string store)
    {
        var digits = store.Split('(', ')') is [_, var inside, ..] ? inside.Split(',') : [];
        var scale = digits.Length > 1 && int.TryParse(digits[1], out var s) ? s : 0;
        if (digits.Length == 0 || !int.TryParse(digits[0], out var precision) || scale != 0) return [Decimal, Int, Long, Short, Byte, SByte, UShort, UInt, ULong, Double, Float, BoolAsNumber];
        RelationalTypeMapping first = precision switch { 1 => BoolAsNumber, <= 4 => Byte, 5 => Short, <= 10 => Int, <= 19 => Long, _ => Decimal };
        return [first, BoolAsNumber, SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Decimal, Double, Float];
    }

    public static RelationalTypeMapping? Find(in RelationalTypeMappingInfo info)
    {
        var clr = info.ClrType;
        if (info.StoreTypeName is { } store)
        {
            // Years and months have no .NET type
            if (store.StartsWith("INTERVAL ", StringComparison.OrdinalIgnoreCase))
                return store.Contains("YEAR", StringComparison.OrdinalIgnoreCase) ? null : clr == typeof(TimeOnly) ? Time.WithStoreTypeAndSize(store, null) : clr is null || clr == typeof(TimeSpan) ? Span.WithStoreTypeAndSize(store, null) : null;
            var (open, close) = (store.IndexOf('('), store.IndexOf(')'));
            var name = (open < 0 || close < open ? store : store[..open].TrimEnd() + store[(close + 1)..]).Trim();
            var candidates = name.ToUpperInvariant() switch
            {
                "NUMBER" or "NUMERIC" or "DECIMAL" or "DEC" => Numbers(store), "INTEGER" or "INT" or "SMALLINT" => [Decimal, .. Numbers("(38)")], _ => ByStoreType.GetValueOrDefault(name)
            };
            if (candidates == null) return null;
            var found = clr != null ? candidates.FirstOrDefault(m => m.ClrType == clr) : store.Replace(" ", "").Equals("RAW(16)", StringComparison.OrdinalIgnoreCase) ? Uuid : candidates[0];
            return found?.WithStoreTypeAndSize(store, info.Size);
        }
        if (clr == null) return null;
        if (clr == typeof(string))
        {
            var size = info.Size ?? (info.IsKeyOrIndex ? LongestKey : Longest);
            return size > Longest ? Text.WithStoreTypeAndSize("NCLOB", size) : Text.WithStoreTypeAndSize($"NVARCHAR2({size})", info.Size);
        }
        if (clr == typeof(byte[]))
        {
            var size = info.Size ?? (info.IsRowVersion == true ? 8 : info.IsKeyOrIndex ? LongestKey * 2 : null);
            return size is <= 2000 ? Bytes.WithStoreTypeAndSize($"RAW({size})", size) : Bytes;
        }
        if (clr == typeof(decimal) && (info.Precision ?? info.Scale) != null)
        {
            var (precision, scale) = (info.Precision ?? 18, info.Scale ?? 2);
            return Decimal.WithPrecisionAndScale(precision, scale).WithStoreTypeAndSize($"DECIMAL({precision},{scale})", null);
        }
        if (info.Precision is { } digits)
        {
            if (clr == typeof(DateTime)) return Timestamp.WithStoreTypeAndSize($"TIMESTAMP({digits})", null);
            if (clr == typeof(DateTimeOffset)) return Offset.WithStoreTypeAndSize($"TIMESTAMP({digits}) WITH TIME ZONE", null);
            if (clr == typeof(TimeOnly) || clr == typeof(TimeSpan)) return ByClrType[clr].WithStoreTypeAndSize($"INTERVAL DAY(8) TO SECOND({digits})", null);
        }
        return ByClrType.GetValueOrDefault(clr);
    }

    /// <summary>What CAST calls the type of a value: without a length or decimals that would cut it.</summary>
    public static string InCast(RelationalTypeMapping mapping)
    {
        var type = mapping.Converter?.ProviderClrType ?? mapping.ClrType;
        return type == typeof(decimal) ? "NUMBER" : type == typeof(string) && mapping.Size == null ? "NVARCHAR2(2000)" : mapping.StoreType;
    }
}

internal sealed class OracleDoubleTypeMapping : DoubleTypeMapping
{
    public OracleDoubleTypeMapping(string storeType) : base(storeType, System.Data.DbType.Double) { }
    private OracleDoubleTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new OracleDoubleTypeMapping(parameters);
    // Without the letter it would be a NUMBER
    protected override string GenerateNonNullSqlLiteral(object value) => Convert.ToDouble(value) switch
    {
        double.PositiveInfinity => "BINARY_DOUBLE_INFINITY", double.NegativeInfinity => "-BINARY_DOUBLE_INFINITY", double.NaN => "BINARY_DOUBLE_NAN", var d => FormattableString.Invariant($"{d:R}D")
    };
}

internal sealed class OracleFloatTypeMapping : FloatTypeMapping
{
    public OracleFloatTypeMapping(string storeType) : base(storeType, System.Data.DbType.Single) { }
    private OracleFloatTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new OracleFloatTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => Convert.ToSingle(value) switch
    {
        float.PositiveInfinity => "BINARY_FLOAT_INFINITY", float.NegativeInfinity => "-BINARY_FLOAT_INFINITY", float.NaN => "BINARY_FLOAT_NAN", var f => FormattableString.Invariant($"{f:R}F")
    };
}

internal sealed class OracleBytesTypeMapping : ByteArrayTypeMapping
{
    public OracleBytesTypeMapping(string storeType) : base(storeType, System.Data.DbType.Binary) { }
    private OracleBytesTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new OracleBytesTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => $"HEXTORAW('{Convert.ToHexString((byte[])value)}')";
}

/// <summary>Oracle has no type for a Guid, so it is its 16 bytes, as Guid.ToByteArray gives them.</summary>
internal sealed class OracleGuidTypeMapping : RelationalTypeMapping
{
    private static readonly ValueConverter<Guid, byte[]> Bytes = new(v => v.ToByteArray(), v => new Guid(v));

    public OracleGuidTypeMapping(string storeType)
        : base(new RelationalTypeMappingParameters(new CoreTypeMappingParameters(typeof(Guid), Bytes, jsonValueReaderWriter: JsonGuidReaderWriter.Instance), storeType, StoreTypePostfix.None, System.Data.DbType.Binary)) { }
    private OracleGuidTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new OracleGuidTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => $"HEXTORAW('{Convert.ToHexString(value as byte[] ?? ((Guid)value).ToByteArray())}')";
}

/// <summary>Nor one for a time of day, which is the time since midnight.</summary>
internal sealed class OracleTimeTypeMapping : RelationalTypeMapping
{
    private static readonly ValueConverter<TimeOnly, TimeSpan> Span = new(v => v.ToTimeSpan(), v => TimeOnly.FromTimeSpan(v));

    public OracleTimeTypeMapping(string storeType)
        : base(new RelationalTypeMappingParameters(new CoreTypeMappingParameters(typeof(TimeOnly), Span, jsonValueReaderWriter: JsonTimeOnlyReaderWriter.Instance), storeType, StoreTypePostfix.None, null)) { }
    private OracleTimeTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new OracleTimeTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => $"INTERVAL '0 {(value is TimeOnly t ? t.ToTimeSpan() : (TimeSpan)value):hh\\:mm\\:ss\\.fffffff}' DAY(8) TO SECOND(7)";
}

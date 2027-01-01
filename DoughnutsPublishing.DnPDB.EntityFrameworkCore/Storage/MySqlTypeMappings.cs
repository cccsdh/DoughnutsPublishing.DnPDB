using System.Data;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

/// <summary>.NET types and the types of MySQL that store them, as the usual providers for MySQL choose them.</summary>
internal static class MySqlTypes
{
    private static readonly RelationalTypeMapping
        Bool = new DnpBoolTypeMapping("tinyint(1)"),
        SByte = new SByteTypeMapping("tinyint", DbType.SByte),
        Byte = new ByteTypeMapping("tinyint unsigned", DbType.Byte),
        Short = new ShortTypeMapping("smallint", DbType.Int16),
        UShort = new UShortTypeMapping("smallint unsigned", DbType.UInt16),
        Int = new IntTypeMapping("int", DbType.Int32),
        UInt = new UIntTypeMapping("int unsigned", DbType.UInt32),
        Long = new LongTypeMapping("bigint", DbType.Int64),
        ULong = new ULongTypeMapping("bigint unsigned", DbType.UInt64),
        Float = new MySqlFloatTypeMapping("float"),
        Double = new MySqlDoubleTypeMapping("double"),
        Decimal = new DecimalTypeMapping("decimal(18,2)", DbType.Decimal, 18, 2),
        Char = new MySqlCharTypeMapping("varchar(1)"),
        Text = new MySqlStringTypeMapping("longtext"),
        Bytes = new ByteArrayTypeMapping("longblob", DbType.Binary),
        Uuid = new GuidTypeMapping("char(36)", DbType.Guid),
        Timestamp = new MySqlDateTimeTypeMapping("datetime(6)"),
        Offset = new MySqlDateTimeOffsetTypeMapping("datetime(6)"),
        Date = new DateOnlyTypeMapping("date", DbType.Date),
        Time = new TimeOnlyTypeMapping("time(6)", DbType.Time),
        Span = new MySqlTimeSpanTypeMapping("time(6)");

    private static readonly Dictionary<Type, RelationalTypeMapping> ByClrType = new[]
    {
        Bool, SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Float, Double, Decimal, Char, Uuid, Timestamp, Offset, Date, Time, Span
    }.ToDictionary(m => m.ClrType);

    private static readonly Dictionary<string, RelationalTypeMapping[]> ByStoreType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bool"] = [Bool], ["boolean"] = [Bool], ["tinyint"] = [SByte, Bool], ["tinyint unsigned"] = [Byte, Bool], ["smallint"] = [Short], ["smallint unsigned"] = [UShort], ["mediumint"] = [Int],
        ["mediumint unsigned"] = [UInt], ["int"] = [Int], ["int unsigned"] = [UInt], ["integer"] = [Int], ["integer unsigned"] = [UInt], ["bigint"] = [Long], ["bigint unsigned"] = [ULong],
        ["decimal"] = [Decimal], ["numeric"] = [Decimal], ["float"] = [Float], ["double"] = [Double], ["double precision"] = [Double], ["year"] = [Int, Short], ["bit"] = [ULong, Bool],
        ["char"] = [Text, Char, Uuid], ["varchar"] = [Text, Char, Uuid], ["tinytext"] = [Text], ["text"] = [Text], ["mediumtext"] = [Text], ["longtext"] = [Text], ["json"] = [Text], ["enum"] = [Text], ["set"] = [Text],
        ["binary"] = [Bytes], ["varbinary"] = [Bytes], ["tinyblob"] = [Bytes], ["blob"] = [Bytes], ["mediumblob"] = [Bytes], ["longblob"] = [Bytes],
        ["date"] = [Date], ["time"] = [Time, Span], ["datetime"] = [Timestamp, Offset], ["timestamp"] = [Timestamp, Offset]
    };

    public static RelationalTypeMapping? Find(in RelationalTypeMappingInfo info)
    {
        var clr = info.ClrType;
        if (info.StoreTypeName is { } store)
        {
            var (open, close) = (store.IndexOf('('), store.LastIndexOf(')'));
            var name = (open < 0 || close < open ? store : store[..open].TrimEnd() + store[(close + 1)..]).Trim();
            if (!ByStoreType.TryGetValue(name, out var candidates)) return null;
            var plain = store.Replace(" ", "").ToLowerInvariant();
            var found = clr != null ? candidates.FirstOrDefault(m => m.ClrType == clr) : plain is "tinyint(1)" or "bit(1)" ? Bool : plain == "char(36)" ? Uuid : candidates[0];
            return found?.WithStoreTypeAndSize(store, info.Size);
        }
        if (clr == null) return null;
        // What is in a key needs a length
        if (clr == typeof(string)) return Sized(Text, "varchar", info);
        if (clr == typeof(byte[])) return Sized(Bytes, "varbinary", info);
        if (clr == typeof(decimal) && (info.Precision ?? info.Scale) != null)
        {
            var (precision, scale) = (info.Precision ?? 18, info.Scale ?? 2);
            return Decimal.WithPrecisionAndScale(precision, scale).WithStoreTypeAndSize($"decimal({precision},{scale})", null);
        }
        if (info.Precision is { } digits)
        {
            if (clr == typeof(DateTime) || clr == typeof(DateTimeOffset)) return ByClrType[clr].WithStoreTypeAndSize($"datetime({digits})", null);
            if (clr == typeof(TimeOnly) || clr == typeof(TimeSpan)) return ByClrType[clr].WithStoreTypeAndSize($"time({digits})", null);
        }
        return ByClrType.GetValueOrDefault(clr);
    }

    private static RelationalTypeMapping Sized(RelationalTypeMapping mapping, string name, in RelationalTypeMappingInfo info) =>
        (info.Size ?? (info.IsKeyOrIndex ? 255 : null)) is { } size ? mapping.WithStoreTypeAndSize($"{name}({size})", size) : mapping;

    /// <summary>What CAST calls the type of a value.</summary>
    public static string InCast(RelationalTypeMapping mapping)
    {
        var type = mapping.Converter?.ProviderClrType ?? mapping.ClrType;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) type = Enum.GetUnderlyingType(type);
        if (type == typeof(bool) || type == typeof(sbyte) || type == typeof(short) || type == typeof(int) || type == typeof(long)) return "SIGNED";
        if (type == typeof(byte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong)) return "UNSIGNED";
        if (type == typeof(decimal)) return "DECIMAL(28,10)";
        if (type == typeof(float) || type == typeof(double)) return type == typeof(float) ? "FLOAT" : "DOUBLE";
        if (type == typeof(byte[])) return "BINARY";
        if (type == typeof(DateOnly)) return "DATE";
        if (type == typeof(TimeOnly) || type == typeof(TimeSpan)) return "TIME(6)";
        return type == typeof(DateTime) ? "DATETIME(6)" : "CHAR";
    }

    public static string Quote(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "''") + "'";
}

// A backslash escapes there
internal sealed class MySqlStringTypeMapping : StringTypeMapping
{
    public MySqlStringTypeMapping(string storeType) : base(storeType, System.Data.DbType.String) { }
    private MySqlStringTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new MySqlStringTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => MySqlTypes.Quote((string)value);
}

internal sealed class MySqlCharTypeMapping : CharTypeMapping
{
    public MySqlCharTypeMapping(string storeType) : base(storeType, System.Data.DbType.String) { }
    private MySqlCharTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new MySqlCharTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => MySqlTypes.Quote(Convert.ToChar(value).ToString());
}

// 1.5 is a decimal there, and 1.5E0 is not
internal sealed class MySqlDoubleTypeMapping : DoubleTypeMapping
{
    public MySqlDoubleTypeMapping(string storeType) : base(storeType, System.Data.DbType.Double) { }
    private MySqlDoubleTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new MySqlDoubleTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => base.GenerateNonNullSqlLiteral(value) is var s && s.Contains('E') ? s : s + "E0";
}

internal sealed class MySqlFloatTypeMapping : FloatTypeMapping
{
    public MySqlFloatTypeMapping(string storeType) : base(storeType, System.Data.DbType.Single) { }
    private MySqlFloatTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new MySqlFloatTypeMapping(parameters);
    protected override string GenerateNonNullSqlLiteral(object value) => base.GenerateNonNullSqlLiteral(value) is var s && s.Contains('E') ? s : s + "E0";
}

internal sealed class MySqlDateTimeTypeMapping : DateTimeTypeMapping
{
    public MySqlDateTimeTypeMapping(string storeType) : base(storeType, System.Data.DbType.DateTime2) { }
    private MySqlDateTimeTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new MySqlDateTimeTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "TIMESTAMP '{0:yyyy-MM-dd HH:mm:ss.ffffff}'";
}

/// <summary>MySQL keeps no offsets, so the time is that of UTC.</summary>
internal sealed class MySqlDateTimeOffsetTypeMapping : RelationalTypeMapping
{
    private static readonly ValueConverter<DateTimeOffset, DateTime> Utc = new(v => v.UtcDateTime, v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)));

    public MySqlDateTimeOffsetTypeMapping(string storeType)
        : base(new RelationalTypeMappingParameters(new CoreTypeMappingParameters(typeof(DateTimeOffset), Utc, jsonValueReaderWriter: new JsonConvertedValueReaderWriter<DateTimeOffset, DateTime>(JsonDateTimeReaderWriter.Instance, Utc)),
            storeType, StoreTypePostfix.None, System.Data.DbType.DateTime2)) { }
    private MySqlDateTimeOffsetTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new MySqlDateTimeOffsetTypeMapping(parameters);
    protected override string SqlLiteralFormatString => "TIMESTAMP '{0:yyyy-MM-dd HH:mm:ss.ffffff}'";
}

internal sealed class MySqlTimeSpanTypeMapping : TimeSpanTypeMapping
{
    public MySqlTimeSpanTypeMapping(string storeType) : base(storeType, null) { }
    private MySqlTimeSpanTypeMapping(RelationalTypeMappingParameters parameters) : base(parameters) { }
    protected override RelationalTypeMapping Clone(RelationalTypeMappingParameters parameters) => new MySqlTimeSpanTypeMapping(parameters);
    // Hours go beyond 24 there. A TIME ends at 838 hours, while a difference between two dates does not
    protected override string GenerateNonNullSqlLiteral(object value)
    {
        var t = (TimeSpan)value;
        if (t.Duration() > new TimeSpan(838, 59, 59)) return FormattableString.Invariant($"DNPDB_SPAN({t.Ticks / 10_000_000m})");
        return FormattableString.Invariant($"TIME '{(t < TimeSpan.Zero ? "-" : "")}{(int)t.Duration().TotalHours:00}:{t.Duration():mm\\:ss\\.ffffff}'");
    }
}

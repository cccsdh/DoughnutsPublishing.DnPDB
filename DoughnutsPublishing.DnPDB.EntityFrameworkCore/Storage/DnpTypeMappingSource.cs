using System.Data;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

/// <summary>.NET types and the DnPDB types that store them.</summary>
public sealed class DnpTypeMappingSource(TypeMappingSourceDependencies dependencies, RelationalTypeMappingSourceDependencies relationalDependencies, DnpSingletonOptions options)
    : RelationalTypeMappingSource(dependencies, relationalDependencies)
{
    private static readonly RelationalTypeMapping
        Bool = new DnpBoolTypeMapping("BOOLEAN"),
        SByte = new SByteTypeMapping("TINYINT", DbType.SByte),
        Byte = new ByteTypeMapping("SMALLINT", DbType.Byte),
        Short = new ShortTypeMapping("SMALLINT", DbType.Int16),
        UShort = new UShortTypeMapping("INTEGER", DbType.UInt16),
        Int = new IntTypeMapping("INTEGER", DbType.Int32),
        UInt = new UIntTypeMapping("BIGINT", DbType.UInt32),
        Long = new LongTypeMapping("BIGINT", DbType.Int64),
        ULong = new ULongTypeMapping("NUMERIC(20,0)", DbType.UInt64),
        Float = new FloatTypeMapping("REAL", DbType.Single),
        Double = new DoubleTypeMapping("DOUBLE PRECISION", DbType.Double),
        Decimal = new DecimalTypeMapping("NUMERIC(18,2)", DbType.Decimal, 18, 2),
        Char = new CharTypeMapping("VARCHAR(1)", DbType.String),
        Text = new StringTypeMapping("VARCHAR", DbType.String),
        Bytes = new ByteArrayTypeMapping("VARBINARY", DbType.Binary),
        Uuid = new DnpGuidTypeMapping("UUID"),
        Timestamp = new DnpDateTimeTypeMapping("TIMESTAMP(7)"),
        TimestampTz = new DnpDateTimeOffsetTypeMapping("TIMESTAMP(7) WITH TIME ZONE"),
        TimestampTzDuck = new DnpDateTimeOffsetTypeMapping("TIMESTAMP(7) WITH TIME ZONE", true),
        Date = new DateOnlyTypeMapping("DATE", DbType.Date),
        Time = new TimeOnlyTypeMapping("TIME(7)", DbType.Time),
        Interval = new DnpTimeSpanTypeMapping("INTERVAL DAY(8) TO SECOND(7)");

    private static readonly Dictionary<Type, RelationalTypeMapping> ByClrType = new[]
    {
        Bool, SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Float, Double, Decimal, Char, Uuid, Timestamp, TimestampTz, Date, Time, Interval
    }.ToDictionary(m => m.ClrType);

    private static readonly Dictionary<string, RelationalTypeMapping[]> ByStoreType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BOOLEAN"] = [Bool], ["TINYINT"] = [SByte], ["SMALLINT"] = [Short, Byte], ["INTEGER"] = [Int, UShort], ["INT"] = [Int, UShort],
        ["BIGINT"] = [Long, UInt], ["NUMERIC"] = [Decimal, ULong], ["DECIMAL"] = [Decimal, ULong], ["DECFLOAT"] = [Decimal],
        ["REAL"] = [Float], ["DOUBLE PRECISION"] = [Double], ["DOUBLE"] = [Double], ["UUID"] = [Uuid], ["DATE"] = [Date], ["TIME"] = [Time],
        ["TIMESTAMP"] = [Timestamp], ["TIMESTAMP WITH TIME ZONE"] = [TimestampTz],
        ["VARCHAR"] = [Text, Char], ["CHARACTER VARYING"] = [Text, Char], ["CHAR"] = [Text, Char], ["CHARACTER"] = [Text, Char],
        ["CLOB"] = [Text], ["JSON"] = [Text], ["CHARACTER LARGE OBJECT"] = [Text],
        ["VARBINARY"] = [Bytes], ["BINARY VARYING"] = [Bytes], ["BINARY"] = [Bytes], ["BLOB"] = [Bytes], ["BINARY LARGE OBJECT"] = [Bytes]
    };

    private static readonly Dictionary<string, RelationalTypeMapping> DuckDbTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UTINYINT"] = Byte.WithStoreTypeAndSize("UTINYINT", null), ["USMALLINT"] = UShort.WithStoreTypeAndSize("USMALLINT", null), ["UINTEGER"] = UInt.WithStoreTypeAndSize("UINTEGER", null), ["UBIGINT"] = ULong.WithStoreTypeAndSize("UBIGINT", null),
        ["FLOAT"] = Float.WithStoreTypeAndSize("FLOAT", null), ["INTERVAL"] = Interval.WithStoreTypeAndSize("INTERVAL", null)
    };

    protected override RelationalTypeMapping? FindMapping(in RelationalTypeMappingInfo info)
    {
        if (options.MySql) return MySqlTypes.Find(info) ?? base.FindMapping(info);
        if (options.Oracle) return OracleTypes.Find(info) ?? base.FindMapping(info);
        if (options.Firebird) return FirebirdTypes.Find(info) ?? base.FindMapping(info);
        var clr = info.ClrType;
        if (info.StoreTypeName is { } store)
        {
            // Years and months have no .NET type
            if (store.StartsWith("INTERVAL ", StringComparison.OrdinalIgnoreCase))
                return clr is null || clr == typeof(TimeSpan) ? store.Contains("YEAR", StringComparison.OrdinalIgnoreCase) || store.Contains("MONTH", StringComparison.OrdinalIgnoreCase) ? null
                    : Interval.WithStoreTypeAndSize(store, null) : base.FindMapping(info);
            if (options.Duck && DuckDbTypes.GetValueOrDefault(store) is { } own && (clr == null || clr == own.ClrType)) return own;
            if (!ByStoreType.TryGetValue(BaseName(store), out var candidates)) return base.FindMapping(info);
            if (options.Duck && candidates[0] == TimestampTz) candidates = [TimestampTzDuck];
            var found = clr == null ? candidates[0] : candidates.FirstOrDefault(m => m.ClrType == clr);
            return found?.WithStoreTypeAndSize(store, info.Size);
        }
        if (clr == null) return base.FindMapping(info);
        if (clr == typeof(string)) return Sized(Text, "VARCHAR", info);
        if (clr == typeof(byte[])) return Sized(Bytes, "VARBINARY", info);
        if (clr == typeof(decimal) && (info.Precision ?? info.Scale) != null)
        {
            var (precision, scale) = (info.Precision ?? 18, info.Scale ?? 2);
            return Decimal.WithPrecisionAndScale(precision, scale).WithStoreTypeAndSize($"NUMERIC({precision},{scale})", null);
        }
        if (info.Precision is { } digits)
        {
            if (clr == typeof(DateTime)) return Timestamp.WithStoreTypeAndSize($"TIMESTAMP({digits})", null);
            if (clr == typeof(DateTimeOffset)) return (options.Duck ? TimestampTzDuck : TimestampTz).WithStoreTypeAndSize($"TIMESTAMP({digits}) WITH TIME ZONE", null);
            if (clr == typeof(TimeOnly)) return Time.WithStoreTypeAndSize($"TIME({digits})", null);
        }
        if (options.Duck && clr == typeof(DateTimeOffset)) return TimestampTzDuck;
        return ByClrType.GetValueOrDefault(clr) ?? base.FindMapping(info);
    }

    private static RelationalTypeMapping Sized(RelationalTypeMapping mapping, string name, in RelationalTypeMappingInfo info) =>
        info.Size is { } size ? mapping.WithStoreTypeAndSize($"{name}({size})", size) : mapping;

    // "TIMESTAMP(3) WITH TIME ZONE" -> "TIMESTAMP WITH TIME ZONE"
    private static string BaseName(string store)
    {
        var open = store.IndexOf('(');
        var close = store.IndexOf(')');
        return (open < 0 || close < open ? store : store[..open].TrimEnd() + store[(close + 1)..]).Trim();
    }
}

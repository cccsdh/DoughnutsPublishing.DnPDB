using System.Globalization;
using System.Text.Json;
using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB;

/// <summary>Between .NET values and SQL values.</summary>
internal static class Clr
{
    public static Type TypeOf(SqlType t) => t.Code switch
    {
        SqlTypeCode.Boolean => typeof(bool),
        // TINYINT(1) and numbers without a sign are of MySQL
        SqlTypeCode.TinyInt => t.Variant == Variant.Byte ? typeof(byte) : t.Length == 1 ? typeof(bool) : typeof(sbyte),
        SqlTypeCode.SmallInt => t.Variant == Variant.Unsigned ? typeof(ushort) : t.Variant == Variant.Year ? typeof(int) : typeof(short),
        SqlTypeCode.Integer => t.Variant is Variant.Unsigned or Variant.MediumUnsigned ? typeof(uint) : typeof(int),
        SqlTypeCode.BigInt => typeof(long),
        SqlTypeCode.Numeric when t.Variant is Variant.Unsigned or Variant.Bits => typeof(ulong),
        SqlTypeCode.Numeric or SqlTypeCode.DecFloat => typeof(decimal),
        SqlTypeCode.Real => typeof(float),
        SqlTypeCode.Double => typeof(double),
        SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob or SqlTypeCode.Json or SqlTypeCode.Enum => typeof(string),
        SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob => typeof(byte[]),
        SqlTypeCode.Date => typeof(DateOnly),
        SqlTypeCode.Time => typeof(TimeOnly),
        SqlTypeCode.Timestamp => typeof(DateTime),
        SqlTypeCode.TimestampTz => typeof(DateTimeOffset),
        SqlTypeCode.IntervalDT => typeof(TimeSpan),
        SqlTypeCode.IntervalYM => typeof(int), // months
        SqlTypeCode.Uuid => typeof(Guid),
        SqlTypeCode.Interval => typeof(TimeSpan),
        SqlTypeCode.Array when t.Element == null => TypeOfDuck(t),
        SqlTypeCode.Array => TypeOf(t.Element!).MakeArrayType(),
        _ => typeof(object)
    };

    public static object ToObject(in SqlValue v, SqlType t) => v.Kind switch
    {
        Kind.Null => DBNull.Value,
        Kind.Boolean => v.IsTrue,
        Kind.Integer => t.Code switch
        {
            // Without the first cast, all of them would become decimals
            SqlTypeCode.Integer => t.Variant is Variant.Unsigned or Variant.MediumUnsigned ? (uint)v.Bits : (object)(int)v.Bits,
            SqlTypeCode.SmallInt => t.Variant == Variant.Unsigned ? (ushort)v.Bits : t.Variant == Variant.Year ? (int)v.Bits : (object)(short)v.Bits,
            SqlTypeCode.TinyInt => t.Variant == Variant.Byte ? (byte)v.Bits : t.Length == 1 ? v.Bits != 0 : (object)(sbyte)v.Bits,
            SqlTypeCode.Numeric when t.Variant is Variant.Unsigned or Variant.Bits => (ulong)v.Bits,
            SqlTypeCode.Numeric or SqlTypeCode.DecFloat => (decimal)v.Bits,
            _ => v.Bits
        },
        Kind.Decimal => t.Variant is Variant.Unsigned or Variant.Bits ? (ulong)v.AsDecimal : (object)v.AsDecimal,
        Kind.Double => t.Code == SqlTypeCode.Real ? (object)(float)v.AsDouble : v.AsDouble,
        Kind.String or Kind.Json or Kind.Enum => v.AsString,
        Kind.Binary => v.AsBytes.Clone(), // the stored bytes must not change
        Kind.Date => v.AsDate,
        Kind.Time => new TimeOnly(v.Bits),
        Kind.Timestamp => new DateTime(v.Bits),
        Kind.TimestampTz => v.AsDateTimeOffset,
        Kind.IntervalDT => new TimeSpan(v.Bits),
        Kind.IntervalYM => (int)v.Bits,
        Kind.Interval => Span(v),
        Kind.Array when t.Element == null => ToObjectDuck(v, t),
        // With NULL in it, the elements must allow it
        Kind.Array => Items(TypeOf(t.Element!) is { IsValueType: true } e && Array.Exists(v.AsArray, i => i.IsNull) ? typeof(Nullable<>).MakeGenericType(e) : TypeOf(t.Element!), v, t),
        _ => v.AsGuid
    };

    // ---- As Firebird's provider for .NET has them

    public static Type TypeOfFb(SqlType t) => t.Code switch
    {
        SqlTypeCode.Numeric when t is { Variant: Variant.Scaled, Scale: 0 } => typeof(System.Numerics.BigInteger),
        SqlTypeCode.Date => typeof(DateTime),
        SqlTypeCode.Time => typeof(TimeSpan),
        SqlTypeCode.Binary when t.Length == 16 => typeof(Guid),
        SqlTypeCode.Null => typeof(string),
        _ => TypeOf(t)
    };

    public static object ToObjectFb(in SqlValue v, SqlType t) => v.Kind switch
    {
        Kind.Integer or Kind.Decimal when t is { Code: SqlTypeCode.Numeric, Variant: Variant.Scaled, Scale: 0 } => new System.Numerics.BigInteger(v.AsDecimal),
        // The provider divides by a power of ten, so that no zeros stand at the end
        Kind.Decimal => OracleText.Strip(v.AsDecimal),
        Kind.Date => v.AsDate.ToDateTime(TimeOnly.MinValue),
        Kind.Time => new TimeSpan(v.Bits),
        Kind.Binary when t is { Code: SqlTypeCode.Binary, Length: 16 } => new Guid(v.AsBytes, true),
        _ => ToObject(v, t)
    };

    // ---- As DuckDB's provider for .NET has them

    public static Type TypeOfDuck(SqlType t) => t.Code switch
    {
        SqlTypeCode.Numeric when t.Variant == Variant.Hugeint => typeof(Int128),
        SqlTypeCode.Numeric when t.Variant == Variant.Uhugeint => typeof(UInt128),
        SqlTypeCode.TimestampTz => typeof(DateTime),
        SqlTypeCode.Array => t.Variant switch
        {
            Variant.Struct or Variant.Tuple => typeof(Dictionary<string, object?>), Variant.Union => typeof(object),
            Variant.Map => typeof(Dictionary<,>).MakeGenericType(TypeOfDuck(t.Fields![0].Type), TypeOfDuck(t.Fields[1].Type)), _ => typeof(List<>).MakeGenericType(TypeOfDuck(t.Element!))
        },
        _ => TypeOf(t)
    };

    /// <summary>Whole numbers of 128 bits, lists, and dictionaries for structs and maps.</summary>
    public static object ToObjectDuck(in SqlValue v, SqlType t)
    {
        if (v.IsNull) return DBNull.Value;
        switch (t.Code)
        {
            case SqlTypeCode.Numeric when t.Variant == Variant.Hugeint: return (Int128)v.AsDecimal;
            case SqlTypeCode.Numeric when t.Variant == Variant.Uhugeint: return (UInt128)v.AsDecimal;
            case SqlTypeCode.TimestampTz: return new DateTime(v.Bits, DateTimeKind.Utc);
            case SqlTypeCode.Array: break;
            default: return ToObject(v, t);
        }
        var items = v.AsArray;
        switch (t.Variant)
        {
            case Variant.Struct or Variant.Tuple:
            {
                var fields = new Dictionary<string, object?>();
                for (var i = 0; i < items.Length; i++) fields[t.Variant == Variant.Tuple ? i.ToString(CultureInfo.InvariantCulture) : t.Fields![i].Name] = Inner(items[i], t.Fields![i].Type);
                return fields;
            }
            case Variant.Map:
            {
                var value = Inside(t.Fields![1].Type, Array.Exists(items, e => e.AsArray[1].IsNull));
                var map = (System.Collections.IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(TypeOfDuck(t.Fields[0].Type), value))!;
                foreach (var e in items) map.Add(Inner(e.AsArray[0], t.Fields[0].Type)!, Inner(e.AsArray[1], t.Fields[1].Type));
                return map;
            }
            case Variant.Union: return ToObjectDuck(items[1], t.Fields![items[0].Bits].Type);
            default:
            {
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(Inside(t.Element!, Array.Exists(items, i => i.IsNull))))!;
                foreach (var i in items) list.Add(Inner(i, t.Element!));
                return list;
            }
        }

        static object? Inner(in SqlValue x, SqlType type) => x.IsNull ? null : ToObjectDuck(x, type);
        static Type Inside(SqlType type, bool nulls) => TypeOfDuck(type) is { IsValueType: true } plain && nulls ? typeof(Nullable<>).MakeGenericType(plain) : TypeOfDuck(type);
    }

    // A struct as a dictionary or as an object with properties of the same names, and a map as a dictionary
    private static object? Nested(Type type, in SqlValue v, SqlType t)
    {
        var items = v.AsArray;
        if (DuckDbText.IsUnion(t)) return To(type, items[1], t.Fields![items[0].Bits].Type);
        if (type.IsGenericType && type.GenericTypeArguments is [var key, var value] && type.IsAssignableFrom(typeof(Dictionary<,>).MakeGenericType(key, value)))
        {
            var map = (System.Collections.IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(key, value))!;
            if (DuckDbText.IsMap(t)) foreach (var e in items) map.Add(To(key, e.AsArray[0], t.Fields![0].Type), Or(value, e.AsArray[1], t.Fields![1].Type));
            else if (key == typeof(string)) for (var i = 0; i < items.Length; i++) map.Add(t.Fields![i].Name, Or(value, items[i], t.Fields[i].Type));
            else return null;
            return map;
        }
        if (!DuckDbText.IsStruct(t) || type.IsPrimitive || type == typeof(string) || type.IsValueType == false && type.GetConstructor(Type.EmptyTypes) == null) return null;
        var o = Activator.CreateInstance(type)!;
        for (var i = 0; i < items.Length; i++)
            if (type.GetProperty(t.Fields![i].Name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase) is { CanWrite: true } p) p.SetValue(o, Or(p.PropertyType, items[i], t.Fields[i].Type));
        return o;

        static object? Or(Type type, in SqlValue x, SqlType of) => !x.IsNull ? type == typeof(object) ? ToObjectDuck(x, of) : To(type, x, of)
            : type.IsValueType && Nullable.GetUnderlyingType(type) == null ? throw new InvalidCastException($"The value has a NULL. Read it with {type.Name}?.") : null;
    }

    private static TimeSpan Span(in SqlValue v) => v.IntervalMonths == 0 ? new TimeSpan(v.IntervalDays * TimeSpan.TicksPerDay + v.Bits)
        : throw new InvalidCastException("An interval with months is no TimeSpan. Read it as a DnpDbInterval.");

    private static Array Items(Type element, in SqlValue v, SqlType t)
    {
        var items = v.AsArray;
        var a = Array.CreateInstance(element, items.Length);
        for (var i = 0; i < items.Length; i++)
        {
            if (!items[i].IsNull) a.SetValue(To(element, items[i], t.Element!), i);
            else if (element.IsValueType && Nullable.GetUnderlyingType(element) == null) throw new InvalidCastException($"The array has a NULL. Read it as {element.Name}?[].");
        }
        return a;
    }

    /// <summary>Converts to the type that is asked for when nothing gets lost.</summary>
    public static object To(Type type, in SqlValue v, SqlType t)
    {
        if (type == typeof(object)) return ToObject(v, t);
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum && v.Kind == Kind.Integer) return Enum.ToObject(type, v.Bits);
        // The names of a database are often in snake_case
        if (type.IsEnum && v.Kind == Kind.Enum && Enum.TryParse(type, v.AsString.Replace("_", "").Replace(" ", "").Replace("-", ""), true, out var named)) return named!;
        var code = Type.GetTypeCode(type);
        switch (v.Kind)
        {
            case Kind.Boolean when code == TypeCode.Boolean: return v.IsTrue;
            case Kind.Integer or Kind.Decimal when type == typeof(Int128): return (Int128)v.AsDecimal;
            case Kind.Integer or Kind.Decimal when type == typeof(UInt128): return (UInt128)v.AsDecimal;
            case Kind.Integer or Kind.Decimal when type == typeof(System.Numerics.BigInteger): return new System.Numerics.BigInteger(v.AsDecimal);
            case Kind.Integer or Kind.Decimal or Kind.Double when code is >= TypeCode.SByte and <= TypeCode.Decimal:
                if (code == TypeCode.Decimal) return v.AsDecimal;
                if (code == TypeCode.Double) return v.AsDouble;
                if (code == TypeCode.Single) return (float)v.AsDouble;
                object whole;
                if (v.Kind == Kind.Integer) whole = v.Bits;
                else
                {
                    var d = v.AsDecimal;
                    if (d != decimal.Truncate(d)) throw new InvalidCastException($"{d} is not a whole number.");
                    whole = d;
                }
                return System.Convert.ChangeType(whole, code, CultureInfo.InvariantCulture);
            case Kind.String or Kind.Json or Kind.Enum:
                if (code == TypeCode.String) return v.AsString;
                if (code == TypeCode.Char && v.AsString.Length == 1) return v.AsString[0];
                if (type == typeof(char[])) return v.AsString.ToCharArray();
                if (type == typeof(TextReader)) return new StringReader(v.AsString);
                if (type == typeof(JsonDocument)) return JsonDocument.Parse(v.AsString);
                if (type == typeof(JsonElement)) return JsonSerializer.Deserialize<JsonElement>(v.AsString);
                if (type == typeof(Guid) && Guid.TryParse(v.AsString, out var g)) return g;
                break;
            case Kind.Binary:
                if (type == typeof(byte[])) return v.AsBytes.Clone();
                if (type == typeof(Stream)) return new MemoryStream(v.AsBytes, false);
                if (type == typeof(Guid) && v.AsBytes.Length == 16) return new Guid(v.AsBytes, true);
                break;
            case Kind.Date:
                if (type == typeof(DateOnly)) return v.AsDate;
                if (type == typeof(DateTime)) return v.AsDate.ToDateTime(TimeOnly.MinValue);
                break;
            case Kind.Time:
                if (type == typeof(TimeOnly)) return new TimeOnly(v.Bits);
                if (type == typeof(TimeSpan)) return new TimeSpan(v.Bits);
                break;
            case Kind.Timestamp:
                if (type == typeof(DateTime)) return new DateTime(v.Bits);
                if (type == typeof(DateOnly) && v.Bits % TimeSpan.TicksPerDay == 0) return DateOnly.FromDateTime(new DateTime(v.Bits));
                break;
            case Kind.TimestampTz:
                if (type == typeof(DateTimeOffset)) return v.AsDateTimeOffset;
                if (type == typeof(DateTime)) return v.AsDateTimeOffset.UtcDateTime;
                break;
            case Kind.IntervalDT when type == typeof(TimeSpan): return new TimeSpan(v.Bits);
            // TIME of MySQL
            case Kind.IntervalDT when type == typeof(TimeOnly) && t == MySqlText.Time(t.Scale) && v.Bits is >= 0 and < TimeSpan.TicksPerDay: return new TimeOnly(v.Bits);
            case Kind.Interval:
                if (type == typeof(TimeSpan)) return Span(v);
                if (type == typeof(DnpDbInterval)) return new DnpDbInterval(v.IntervalMonths, v.IntervalDays, new TimeSpan(v.Bits));
                break;
            case Kind.Array when t.Element == null:
                if (Nested(type, v, t) is { } nested) return nested;
                break;
            case Kind.Array:
                if (type == typeof(Array)) return ToObject(v, t);
                if (type.IsArray) return Items(type.GetElementType()!, v, t);
                if (type.IsGenericType && type.GenericTypeArguments is [var item] && type.IsAssignableFrom(typeof(List<>).MakeGenericType(item))) return Activator.CreateInstance(typeof(List<>).MakeGenericType(item), Items(item, v, t))!;
                break;
            case Kind.IntervalYM when code is TypeCode.Int32 or TypeCode.Int64: return System.Convert.ChangeType(v.Bits, code, CultureInfo.InvariantCulture);
            case Kind.Uuid:
                if (type == typeof(Guid)) return v.AsGuid;
                if (code == TypeCode.String) return v.AsGuid.ToString();
                break;
        }
        throw new InvalidCastException($"A value of type {t} cannot be read as {type.Name}.");
    }

    public static (SqlValue Value, SqlType Type) From(object? value, System.Data.DbType? declared)
    {
        var (v, type) = value switch
        {
            null or DBNull => (SqlValue.Null, SqlType.Null),
            string s => (SqlValue.Str(s), SqlType.VarChar),
            int n => (SqlValue.Int(n), SqlType.Integer),
            long n => (SqlValue.Int(n), SqlType.BigInt),
            bool b => (SqlValue.Bool(b), SqlType.Boolean),
            decimal d => (SqlValue.Dec(d), SqlType.Numeric),
            double d => (SqlValue.Dbl(d), SqlType.Double),
            float f => (SqlValue.Dbl(f), SqlType.Real),
            DateTime d => (SqlValue.Timestamp(d.Ticks), SqlType.Timestamp),
            DateTimeOffset d => (SqlValue.TimestampTz(d.UtcTicks, (int)d.Offset.TotalMinutes), SqlType.TimestampTz),
            DateOnly d => (SqlValue.Date(d), SqlType.Date),
            TimeOnly t => (SqlValue.Time(t.Ticks), SqlType.Time),
            TimeSpan t => declared == System.Data.DbType.Time ? (SqlValue.Time(t.Ticks), SqlType.Time) : (SqlValue.Span(t.Ticks), SqlType.DayToSecond),
            Guid g => (SqlValue.Uuid(g), SqlType.Uuid),
            byte[] b => (SqlValue.Bytes((byte[])b.Clone()), SqlType.VarBinary),
            short n => (SqlValue.Int(n), SqlType.SmallInt),
            sbyte n => (SqlValue.Int(n), SqlType.TinyInt),
            byte n => (SqlValue.Int(n), SqlType.SmallInt),
            ushort n => (SqlValue.Int(n), SqlType.Integer),
            uint n => (SqlValue.Int(n), SqlType.BigInt),
            ulong n => (SqlValue.Dec(n), SqlType.Numeric),
            char c => (SqlValue.Str(c.ToString()), SqlType.VarChar),
            char[] c => (SqlValue.Str(new string(c)), SqlType.VarChar),
            ReadOnlyMemory<byte> m => (SqlValue.Bytes(m.ToArray()), SqlType.VarBinary),
            Memory<byte> m => (SqlValue.Bytes(m.ToArray()), SqlType.VarBinary),
            JsonDocument j => (SqlValue.Json(j.RootElement.GetRawText()), SqlType.Json),
            JsonElement j => (SqlValue.Json(j.GetRawText()), SqlType.Json),
            System.Text.Json.Nodes.JsonNode j => (SqlValue.Json(j.ToJsonString()), SqlType.Json),
            Stream s => (SqlValue.Bytes(All(s)), SqlType.VarBinary),
            DnpDbInterval i => (SqlValue.Interval(i.Months, i.Days, i.Time.Ticks), SqlType.Interval),
            System.Collections.IList l when ElementOf(l.GetType()) is { } element => List(l, element),
            Enum e => From(System.Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture), null),
            _ => throw new NotSupportedException($"A parameter cannot be a {value.GetType()}.")
        };
        if (declared is not { } wanted || SqlTypeOf(wanted) is not { } to || to.Code == type.Code) return (v, type);
        return v.IsNull ? (v, to) : (Engine.Convert.Cast(v, to, type), to);
    }

    private static Type? ElementOf(Type list) => list.IsArray ? list.GetElementType() : Array.Find(list.GetInterfaces(), i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GenericTypeArguments[0];

    private static (SqlValue, SqlType) List(System.Collections.IList l, Type element)
    {
        var items = new SqlValue[l.Count];
        SqlType? type = null;
        for (var i = 0; i < items.Length; i++)
        {
            (items[i], var one) = From(l[i], null);
            if (items[i].IsNull) continue;
            if (type != null && one.Code != type.Code) throw new NotSupportedException("The elements of an array must have the same type.");
            type = one;
        }
        return (SqlValue.Array(items), SqlType.ArrayOf(type ?? Empty(Nullable.GetUnderlyingType(element) ?? element)));
    }

    // The type of a list without values
    private static SqlType Empty(Type t) => t == typeof(string) ? SqlType.VarChar : t.IsValueType && t != typeof(JsonElement) ? From(Activator.CreateInstance(t), null).Type : t == typeof(byte[]) ? SqlType.VarBinary : SqlType.VarChar;

    private static byte[] All(Stream s)
    {
        var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    private static SqlType? SqlTypeOf(System.Data.DbType t) => t switch
    {
        System.Data.DbType.Boolean => SqlType.Boolean,
        System.Data.DbType.SByte => SqlType.TinyInt,
        System.Data.DbType.Byte or System.Data.DbType.Int16 => SqlType.SmallInt,
        System.Data.DbType.UInt16 or System.Data.DbType.Int32 => SqlType.Integer,
        System.Data.DbType.UInt32 or System.Data.DbType.Int64 => SqlType.BigInt,
        System.Data.DbType.UInt64 or System.Data.DbType.Decimal or System.Data.DbType.VarNumeric => SqlType.Numeric,
        System.Data.DbType.Currency => new SqlType(SqlTypeCode.Numeric, 19, 4),
        System.Data.DbType.Single => SqlType.Real,
        System.Data.DbType.Double => SqlType.Double,
        System.Data.DbType.String or System.Data.DbType.AnsiString or System.Data.DbType.StringFixedLength or System.Data.DbType.AnsiStringFixedLength => SqlType.VarChar,
        System.Data.DbType.Binary => SqlType.VarBinary,
        System.Data.DbType.Date => SqlType.Date,
        System.Data.DbType.Time => SqlType.Time,
        System.Data.DbType.DateTime or System.Data.DbType.DateTime2 => SqlType.Timestamp,
        System.Data.DbType.DateTimeOffset => SqlType.TimestampTz,
        System.Data.DbType.Guid => SqlType.Uuid,
        _ => null
    };
}

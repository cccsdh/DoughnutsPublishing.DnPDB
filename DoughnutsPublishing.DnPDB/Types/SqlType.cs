namespace DoughnutsPublishing.DnPDB.Engine;

internal enum SqlTypeCode : byte
{
    Null, Boolean, TinyInt, SmallInt, Integer, BigInt, Numeric, DecFloat, Real, Double, Char, VarChar, Clob, Binary, VarBinary, Blob,
    Date, Time, Timestamp, TimestampTz, IntervalYM, IntervalDT, Uuid, Json, Interval, Array, Enum
}

internal enum IntervalField : byte { Year, Month, Day, Hour, Minute, Second }

/// <summary>Types of other databases that are kept like one of ISO SQL, but look, convert or round differently.</summary>
internal enum Variant : byte
{
    None,
    /// <summary>NCHAR and NVARCHAR, whose characters count as two bytes.</summary>
    National,
    /// <summary>A BOOLEAN that is written 1 and 0.</summary>
    Bit,
    /// <summary>A TINYINT from 0 to 255.</summary>
    Byte,
    Money, SmallMoney,
    /// <summary>A TIMESTAMP in steps of 1/300 second.</summary>
    DateTime,
    /// <summary>A TIMESTAMP in steps of a minute.</summary>
    SmallDateTime,
    RowVersion,
    /// <summary>Text that a query made with FOR JSON, and that another takes in as it is.</summary>
    Json,
    /// <summary>A string literal that nothing has given a type yet.</summary>
    Unknown,
    /// <summary>JSON in a normal form, which can be compared.</summary>
    Jsonb,
    /// <summary>Text without regard to case.</summary>
    Citext,
    Inet,
    /// <summary>An array whose values are the fields of a row.</summary>
    Row,
    /// <summary>The number of something in the catalog, which is shown as its name: a table, or a type.</summary>
    RegClass, RegType, RegProc, RegProcedure, RegNamespace,
    /// <summary>A whole number of MySQL without a sign. BIGINT UNSIGNED is a NUMERIC(20) with this.</summary>
    Unsigned,
    Medium, MediumUnsigned, Year,
    /// <summary>BIT(n) of MySQL, a NUMERIC.</summary>
    Bits,
    /// <summary>An enum of MySQL that holds several of its values.</summary>
    Set,
    /// <summary>Strings of MySQL with another collation than the usual one: with regard to accents, to case too, by character, and older ones that ignore blanks at the end.</summary>
    AsCi, AsCs, Bin, Bin0900, GeneralCi, UnicodeCi,
    /// <summary>What stands for a parameter of MySQL that has no value, and is a variable of the session.</summary>
    Variable,
    /// <summary>NUMBER of Oracle, without zeros at the end. Without a length, it holds any number. FLOAT(n) has n as its scale then, and INTEGER the length <see cref="OracleText.WholeLength"/>.</summary>
    Number,
    /// <summary>DATE of Oracle: a TIMESTAMP with whole seconds.</summary>
    OracleDate,
    /// <summary>TIMESTAMP WITH LOCAL TIME ZONE, which shows the time zone of the session.</summary>
    LocalZone,
    /// <summary>A string of Oracle whose length was given in characters, rather than bytes.</summary>
    Characters,
    /// <summary>In PL/SQL, a TABLE or VARRAY, and a variable for a cursor.</summary>
    Collection, Cursor,
    /// <summary>HUGEINT and UHUGEINT of DuckDB, which are whole numbers, and its BIT, which is a string here.</summary>
    Hugeint, Uhugeint, BitString,
    /// <summary>In DuckDB, a whole number in the text, which has the type of what it meets. Its value is in Length.</summary>
    WholeLiteral,
    /// <summary>In DuckDB, an array whose values are the fields of a STRUCT, with names or without, the entries of a MAP, or the number and value of a member of a UNION.</summary>
    Struct, Tuple, Map, Union,
    /// <summary>VARIANT of DuckDB, which is JSON here.</summary>
    Dynamic,
    /// <summary>DECIMAL of Firebird, whose NUMERIC has no mark, and what comes from literals and whole numbers, such as INT128.</summary>
    Decimal, Scaled,
    /// <summary>Strings of Firebird with another collation than by character: by language, and without regard to case, and to accents as well.</summary>
    Unicode, UnicodeNoCase, UnicodeNoAccent
}

/// <summary>The values of a type made with CREATE TYPE, each with the number by which it sorts. Two are the same type if their names are.</summary>
internal sealed record EnumDef(string Schema, string Name, (string Label, long Order)[] Values)
{
    /// <summary>What is between two values, so that others can come between them.</summary>
    public const long Step = 1L << 32;
    public bool Equals(EnumDef? other) => other != null && Schema == other.Schema && Name == other.Name;
    public override int GetHashCode() => HashCode.Combine(Schema, Name);
    public SqlValue this[int i] => SqlValue.Enum(Values[i].Order, Values[i].Label);
    public SqlValue? Find(string label) => Array.FindIndex(Values, v => v.Label == label) is >= 0 and var i ? SqlValue.Enum(Values[i].Order, label) : null;
}

/// <summary>
/// A declared or derived type. <c>Length</c> is the length of strings, the precision of numbers and the digits of an interval's
/// leading field, or -1 without a limit. <c>Scale</c> is the number of decimals, also of seconds.
/// </summary>
internal sealed record WantedType(ObjectName Name, string? Column, int Pos)
{
    /// <summary>Whether it is written table%ROWTYPE.</summary>
    public bool IsRow { get; init; }
    /// <summary>Where table.column%TYPE ends in the text.</summary>
    public int End { get; init; } = -1;
}

internal sealed record SqlType(SqlTypeCode Code, int Length = -1, int Scale = 0, IntervalField From = default, IntervalField To = default)
{
    public const int MaxPrecision = 28;

    public Variant Variant { get; init; }
    /// <summary>The type of the values in an array.</summary>
    public SqlType? Element { get; init; }
    /// <summary>The columns of a row.</summary>
    public Col[]? Fields { get; init; }
    /// <summary>The values that an enum has.</summary>
    public EnumDef? Enum { get; init; }
    /// <summary>The name of a type that the catalog must know, or that a table has: with a column, the type of that.</summary>
    public WantedType? Wanted { get; init; }
    /// <summary>In PL/SQL, what a record or collection is like.</summary>
    public PsShape? Shape { get; init; }
    /// <summary>The domain it was made with, or in PL/SQL the name of a type with a range, such as PLS_INTEGER.</summary>
    public string? Domain { get; init; }
    public static SqlType ArrayOf(SqlType element) => new(SqlTypeCode.Array) { Element = element };

    public static readonly SqlType
        Null = new(SqlTypeCode.Null), Boolean = new(SqlTypeCode.Boolean), TinyInt = new(SqlTypeCode.TinyInt), SmallInt = new(SqlTypeCode.SmallInt),
        Integer = new(SqlTypeCode.Integer), BigInt = new(SqlTypeCode.BigInt), Numeric = new(SqlTypeCode.Numeric), DecFloat = new(SqlTypeCode.DecFloat),
        Real = new(SqlTypeCode.Real), Double = new(SqlTypeCode.Double), VarChar = new(SqlTypeCode.VarChar), Clob = new(SqlTypeCode.Clob),
        VarBinary = new(SqlTypeCode.VarBinary), Blob = new(SqlTypeCode.Blob), Date = new(SqlTypeCode.Date), Time = new(SqlTypeCode.Time, -1, 7),
        Timestamp = new(SqlTypeCode.Timestamp, -1, 7), TimestampTz = new(SqlTypeCode.TimestampTz, -1, 7),
        YearToMonth = new(SqlTypeCode.IntervalYM, 9, 0, IntervalField.Year, IntervalField.Month),
        DayToSecond = new(SqlTypeCode.IntervalDT, 8, 7, IntervalField.Day, IntervalField.Second),
        Uuid = new(SqlTypeCode.Uuid), Json = new(SqlTypeCode.Json), Interval = new(SqlTypeCode.Interval, -1, 6), Unknown = VarChar with { Variant = Variant.Unknown }, Number = Numeric with { Variant = Variant.Number }, OracleDate = new(SqlTypeCode.Timestamp, -1, 0) { Variant = Variant.OracleDate }, Jsonb = Json with { Variant = Variant.Jsonb };

    public bool IsInteger => Code is >= SqlTypeCode.TinyInt and <= SqlTypeCode.BigInt;
    public bool IsDecimal => Code is SqlTypeCode.Numeric or SqlTypeCode.DecFloat;
    public bool IsFloat => Code is SqlTypeCode.Real or SqlTypeCode.Double;
    public bool IsNumber => Code is >= SqlTypeCode.TinyInt and <= SqlTypeCode.Double;
    public bool IsString => Code is SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob;
    public bool IsBinary => Code is SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob;
    public bool IsInterval => Code is SqlTypeCode.IntervalYM or SqlTypeCode.IntervalDT;
    public bool IsDateTime => Code is >= SqlTypeCode.Date and <= SqlTypeCode.TimestampTz;
    public bool IsNull => Code == SqlTypeCode.Null;

    public Kind Kind => Code switch
    {
        SqlTypeCode.Null => Kind.Null,
        SqlTypeCode.Boolean => Kind.Boolean,
        SqlTypeCode.TinyInt or SqlTypeCode.SmallInt or SqlTypeCode.Integer or SqlTypeCode.BigInt => Kind.Integer,
        SqlTypeCode.Numeric or SqlTypeCode.DecFloat => Kind.Decimal,
        SqlTypeCode.Real or SqlTypeCode.Double => Kind.Double,
        SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob => Kind.String,
        SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob => Kind.Binary,
        SqlTypeCode.Date => Kind.Date,
        SqlTypeCode.Time => Kind.Time,
        SqlTypeCode.Timestamp => Kind.Timestamp,
        SqlTypeCode.TimestampTz => Kind.TimestampTz,
        SqlTypeCode.IntervalYM => Kind.IntervalYM,
        SqlTypeCode.IntervalDT => Kind.IntervalDT,
        SqlTypeCode.Uuid => Kind.Uuid,
        SqlTypeCode.Interval => Kind.Interval,
        SqlTypeCode.Array => Kind.Array,
        SqlTypeCode.Enum => Kind.Enum,
        _ => Kind.Json
    };

    /// <summary>The type name without lengths, as INFORMATION_SCHEMA and GetDataTypeName give it.</summary>
    public string Name => Code switch
    {
        SqlTypeCode.Null => "NULL",
        SqlTypeCode.Double => "DOUBLE PRECISION",
        SqlTypeCode.Char => "CHARACTER",
        SqlTypeCode.VarChar => "CHARACTER VARYING",
        SqlTypeCode.Clob => "CHARACTER LARGE OBJECT",
        SqlTypeCode.VarBinary => "BINARY VARYING",
        SqlTypeCode.Blob => "BINARY LARGE OBJECT",
        SqlTypeCode.TimestampTz => "TIMESTAMP WITH TIME ZONE",
        SqlTypeCode.IntervalYM or SqlTypeCode.IntervalDT => "INTERVAL",
        SqlTypeCode.Enum => Enum?.Name ?? Variant.ToString().ToLowerInvariant(),
        SqlTypeCode.Array => Element == null ? "RECORD" : Element.Name + " ARRAY",
        _ => Code.ToString().ToUpperInvariant()
    };

    public override string ToString() => Variant >= Variant.Decimal ? FirebirdText.Declared(this) : Variant >= Variant.Hugeint ? DuckDbText.NameOf(this) : Variant >= Variant.Number ? OracleText.NameOf(this) : Variant is not (Variant.None or Variant.National or Variant.Json or Variant.Unknown) ? Variant switch { Variant.Byte => "TINYINT", _ => Variant.ToString().ToUpperInvariant() } : (Variant is Variant.None or Variant.Unknown ? "" : "N") + Plain;

    private string Plain => Code switch
    {
        SqlTypeCode.Numeric when Length >= 0 => $"NUMERIC({Length},{Scale})",
        SqlTypeCode.Char => $"CHAR({Length})",
        SqlTypeCode.VarChar => Length < 0 ? "VARCHAR" : $"VARCHAR({Length})",
        SqlTypeCode.Clob => Length < 0 ? "CLOB" : $"CLOB({Length})",
        SqlTypeCode.Binary => $"BINARY({Length})",
        SqlTypeCode.VarBinary => Length < 0 ? "VARBINARY" : $"VARBINARY({Length})",
        SqlTypeCode.Blob => Length < 0 ? "BLOB" : $"BLOB({Length})",
        SqlTypeCode.Time => $"TIME({Scale})",
        SqlTypeCode.Timestamp => $"TIMESTAMP({Scale})",
        SqlTypeCode.TimestampTz => $"TIMESTAMP({Scale}) WITH TIME ZONE",
        SqlTypeCode.IntervalYM or SqlTypeCode.IntervalDT => "INTERVAL " + Qualifier,
        SqlTypeCode.Array => $"{Element} ARRAY",
        _ => Name
    };

    private string Qualifier
    {
        get
        {
            string from = From.ToString().ToUpperInvariant(), to = To.ToString().ToUpperInvariant();
            if (From == To) return From == IntervalField.Second ? $"SECOND({Length},{Scale})" : $"{from}({Length})";
            return $"{from}({Length}) TO {to}" + (To == IntervalField.Second ? $"({Scale})" : "");
        }
    }

    /// <summary>Whether values of two types can be compared.</summary>
    public static bool Comparable(SqlType a, SqlType b)
    {
        if (a.IsNull || b.IsNull) return true;
        if (a.IsNumber && b.IsNumber || a.IsString && b.IsString || a.IsBinary && b.IsBinary) return true;
        if (a.Code == b.Code) return true;
        return a.IsDateTime && b.IsDateTime && a.Code != SqlTypeCode.Time && b.Code != SqlTypeCode.Time;
    }

    /// <summary>The type that holds values of both, for CASE, COALESCE, UNION and the like; null when there is none.</summary>
    public static SqlType? Common(SqlType a, SqlType b)
    {
        if (a == b || b.IsNull) return a;
        if (a.IsNull) return b;
        if (a.IsNumber && b.IsNumber)
        {
            if (a.IsInteger && b.IsInteger) return a.Code > b.Code ? a : b;
            if (a.IsFloat || b.IsFloat) return a.Code == b.Code ? a : Double;
            if (a.Code == SqlTypeCode.DecFloat || b.Code == SqlTypeCode.DecFloat) return DecFloat;
            var (x, y) = (AsNumeric(a), AsNumeric(b));
            if (x.Length < 0 || y.Length < 0) return Numeric;
            var scale = Math.Max(x.Scale, y.Scale);
            var digits = Math.Max(x.Length - x.Scale, y.Length - y.Scale) + scale;
            return digits > MaxPrecision ? Numeric : new SqlType(SqlTypeCode.Numeric, digits, scale);
        }
        if (a.IsString && b.IsString || a.IsBinary && b.IsBinary)
        {
            var (varying, large) = a.IsString ? (SqlTypeCode.VarChar, SqlTypeCode.Clob) : (SqlTypeCode.VarBinary, SqlTypeCode.Blob);
            var code = a.Code == large || b.Code == large ? large : varying;
            return new SqlType(code, a.Length < 0 || b.Length < 0 ? -1 : Math.Max(a.Length, b.Length));
        }
        if (a.Code == b.Code)
        {
            if (!a.IsInterval) return a with { Scale = Math.Max(a.Scale, b.Scale) };
            return a with { Length = Math.Max(a.Length, b.Length), Scale = Math.Max(a.Scale, b.Scale), From = a.From < b.From ? a.From : b.From, To = a.To > b.To ? a.To : b.To };
        }
        if (a.IsDateTime && b.IsDateTime && a.Code != SqlTypeCode.Time && b.Code != SqlTypeCode.Time)
            return new SqlType(a.Code > b.Code ? a.Code : b.Code, -1, Math.Max(a.Scale, b.Scale));
        return null;

        static SqlType AsNumeric(SqlType t) => t.Code switch
        {
            SqlTypeCode.TinyInt => new(SqlTypeCode.Numeric, 3),
            SqlTypeCode.SmallInt => new(SqlTypeCode.Numeric, 5),
            SqlTypeCode.Integer => new(SqlTypeCode.Numeric, 10),
            SqlTypeCode.BigInt => new(SqlTypeCode.Numeric, 19),
            _ => t
        };
    }
}

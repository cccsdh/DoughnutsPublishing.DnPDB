using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The statistics of one or two numbers, from sums as Firebird keeps them, so that the last digits agree.</summary>
internal sealed class FirebirdStatistics(string name, bool two) : Accumulator
{
    private long _n;
    private double _x, _xx, _y, _yy, _xy;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull || two && v[1].IsNull) return;
        // The first is what depends on the second
        double y = v[0].AsDouble, x = two ? v[1].AsDouble : y;
        _n++;
        _x += x;
        _xx += x * x;
        _y += y;
        _yy += y * y;
        _xy += x * y;
    }

    public override SqlValue Result()
    {
        if (name == "REGR_COUNT") return SqlValue.Int(_n);
        if (_n == 0 || _n == 1 && name.EndsWith("_SAMP")) return SqlValue.Null;
        double n = _n, sxx = _xx - _x * _x / n, syy = _yy - _y * _y / n, sxy = _xy - _y * _x / n, varX = sxx / n, varY = syy / n, covar = sxy / n;
        switch (name)
        {
            case "VAR_SAMP": return SqlValue.Dbl(sxx / (n - 1));
            case "VAR_POP": return SqlValue.Dbl(varX);
            case "STDDEV_SAMP": return SqlValue.Dbl(Math.Sqrt(sxx / (n - 1)));
            case "STDDEV_POP": return SqlValue.Dbl(Math.Sqrt(varX));
            case "COVAR_SAMP": return SqlValue.Dbl(sxy / (n - 1));
            case "COVAR_POP": return SqlValue.Dbl(covar);
            case "CORR": return Math.Sqrt(varX) * Math.Sqrt(varY) is var d && d != 0 ? SqlValue.Dbl(covar / d) : SqlValue.Null;
            case "REGR_AVGX": return SqlValue.Dbl(_x / n);
            case "REGR_AVGY": return SqlValue.Dbl(_y / n);
            case "REGR_SXX": return SqlValue.Dbl(n * varX);
            case "REGR_SYY": return SqlValue.Dbl(n * varY);
            case "REGR_SXY": return SqlValue.Dbl(n * covar);
        }
        if (varX == 0) return SqlValue.Null;
        var slope = covar / varX;
        return name switch
        {
            "REGR_R2" => SqlValue.Dbl(varY == 0 ? 1 : Math.Pow(covar / (Math.Sqrt(varX) * Math.Sqrt(varY)), 2)),
            "REGR_SLOPE" => SqlValue.Dbl(slope),
            _ => SqlValue.Dbl(_y / n - slope * (_x / n))
        };
    }
}

/// <summary>LIST: the values with a separator, which each row may give anew.</summary>
internal sealed class FirebirdList : Accumulator
{
    private StringBuilder? _text;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        if (_text == null) _text = new StringBuilder(v[0].AsString);
        else _text.Append(v.Length > 1 ? v[1].IsNull ? "" : v[1].AsString : ",").Append(v[0].AsString);
    }

    public override SqlValue Result() => _text == null ? SqlValue.Null : SqlValue.Str(_text.ToString());
}

/// <summary>RDB$DB_KEY: where a row is, as eight bytes.</summary>
internal sealed class XDbKey : X
{
    private readonly int _slot, _table, _ordinal;

    public XDbKey(int slot, TableDef table)
    {
        (_slot, _table, _ordinal) = (slot, table.Id, table.Columns.Length);
        Type = new SqlType(SqlTypeCode.Binary, 8);
        Slots = SlotSet.Of(slot);
    }

    public override SqlValue Eval(Ctx c)
    {
        if (c.Rows[_slot] is not { } row || row[_ordinal].IsNull) return SqlValue.Null;
        var key = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(key, (ushort)(_table + 128));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(key.AsSpan(4), (uint)row[_ordinal].Bits);
        return SqlValue.Bytes(key);
    }

    public override string ToString() => $"#{_slot}.DB_KEY";
}

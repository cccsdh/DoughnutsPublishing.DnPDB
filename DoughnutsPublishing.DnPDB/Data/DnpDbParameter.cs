using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DoughnutsPublishing.DnPDB;

/// <summary>
/// A parameter, written <c>:name</c>, <c>@name</c> or <c>?</c> in SQL. The .NET type of <see cref="Value"/> decides what it is, unless
/// <see cref="DbType"/> is set.
/// </summary>
public sealed class DnpDbParameter : DbParameter
{
    private string _name = string.Empty;
    private DbType? _dbType;

    public DnpDbParameter() { }
    public DnpDbParameter(string name, object? value) { ParameterName = name; Value = value; }

    [AllowNull] public override string ParameterName { get => _name; set => (_name, _plain) = (value ?? string.Empty, null); }
    public override object? Value { get; set; }
    public override DbType DbType { get => _dbType ?? DbType.Object; set => _dbType = value == DbType.Object ? null : value; }
    public override void ResetDbType() => _dbType = null;
    public override bool IsNullable { get; set; }
    public override int Size { get; set; }
    [AllowNull] public override string SourceColumn { get; set; } = string.Empty;
    public override bool SourceColumnNullMapping { get; set; }
    /// <summary>Only databases with the dialect of SQL Server or PostgreSQL have others than <see cref="ParameterDirection.Input"/>.</summary>
    public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;

    internal DbType? Declared => _dbType;
    internal string PlainName => _plain ??= Plain(_name);
    private string? _plain;
    internal static string Plain(string name) => name.Length > 0 && name[0] is '@' or ':' ? name.TrimStart('@', ':') : name;
}

public sealed class DnpDbParameterCollection : DbParameterCollection
{
    private readonly List<DnpDbParameter> _items = [];

    public override int Count => _items.Count;
    public override object SyncRoot => ((ICollection)_items).SyncRoot;

    public DnpDbParameter Add(DnpDbParameter parameter) { _items.Add(parameter); return parameter; }
    public DnpDbParameter AddWithValue(string name, object? value) => Add(new DnpDbParameter(name, value));
    public override int Add(object value) { _items.Add(Cast(value)); return _items.Count - 1; }
    public override void AddRange(Array values) { foreach (var v in values) Add(v!); }
    public override void Clear() => _items.Clear();
    public override bool Contains(object value) => _items.Contains(value);
    public override bool Contains(string value) => IndexOf(value) >= 0;
    public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
    public override IEnumerator GetEnumerator() => _items.GetEnumerator();
    internal bool HasOutput
    {
        get
        {
            foreach (var p in _items) if (p.Direction != ParameterDirection.Input) return true;
            return false;
        }
    }
    internal DnpDbParameter At(int index) => _items[index];
    internal int IndexOfReturnValue() => _items.FindIndex(p => p.Direction == ParameterDirection.ReturnValue);
    public override int IndexOf(object value) => value is DnpDbParameter p ? _items.IndexOf(p) : -1;
    public override int IndexOf(string parameterName)
    {
        // Mostly it is written as it was when the parameter was made
        for (var i = 0; i < _items.Count; i++) if (ReferenceEquals(_items[i].ParameterName, parameterName)) return First(i, _items[i].PlainName);
        var name = DnpDbParameter.Plain(parameterName);
        for (var i = 0; i < _items.Count; i++) if (_items[i].PlainName == name) return i;
        for (var i = 0; i < _items.Count; i++) if (_items[i].PlainName.Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;

        int First(int found, string name)
        {
            for (var i = 0; i < found; i++) if (_items[i].PlainName == name) return i;
            return found;
        }
    }
    public override void Insert(int index, object value) => _items.Insert(index, Cast(value));
    public override void Remove(object value) => _items.Remove(Cast(value));
    public override void RemoveAt(int index) => _items.RemoveAt(index);
    public override void RemoveAt(string parameterName) => _items.RemoveAt(Require(parameterName));
    protected override DbParameter GetParameter(int index) => _items[index];
    protected override DbParameter GetParameter(string parameterName) => _items[Require(parameterName)];
    protected override void SetParameter(int index, DbParameter value) => _items[index] = Cast(value);
    protected override void SetParameter(string parameterName, DbParameter value) => _items[Require(parameterName)] = Cast(value);

    private int Require(string name) => IndexOf(name) is >= 0 and var i ? i : throw new ArgumentException($"There is no parameter '{name}'.", nameof(name));
    private static DnpDbParameter Cast(object value) => value as DnpDbParameter ?? throw new InvalidCastException("Only DnpDbParameter objects can be added.");
}

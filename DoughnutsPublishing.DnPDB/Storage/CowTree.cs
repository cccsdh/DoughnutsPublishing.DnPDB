namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// A B+tree whose nodes are shared between versions. A tree changes only nodes with its own token in place, and copies any other
/// first, so a copy of the tree with a new token is a snapshot that costs nothing.
/// </summary>
internal sealed class CowTree<TKey, TValue, TComparer> where TComparer : struct, IComparer<TKey>
{
    private const int Max = 64;

    private sealed class Node(object token, int capacity, bool leaf)
    {
        public readonly object Token = token;
        public int Count;
        // In an inner node, the smallest key each child may hold; the first is not used
        public TKey[] Keys = new TKey[capacity];
        public TValue[]? Values = leaf ? new TValue[capacity] : null;
        public Node[]? Kids = leaf ? null : new Node[capacity];

        public Node Copy(object token)
        {
            var n = new Node(token, Math.Min(Max, Count + 4), Values != null) { Count = Count };
            Array.Copy(Keys, n.Keys, Count);
            if (Values != null) Array.Copy(Values, n.Values!, Count);
            else Array.Copy(Kids!, n.Kids!, Count);
            return n;
        }

        public void InsertAt(int i, TKey key, TValue value, Node? kid)
        {
            if (Count == Keys.Length)
            {
                var size = Math.Min(Max, Count * 2);
                Array.Resize(ref Keys, size);
                if (Values != null) Array.Resize(ref Values, size);
                else Array.Resize(ref Kids, size);
            }
            Array.Copy(Keys, i, Keys, i + 1, Count - i);
            Keys[i] = key;
            if (Values != null) { Array.Copy(Values, i, Values, i + 1, Count - i); Values[i] = value; }
            else { Array.Copy(Kids!, i, Kids!, i + 1, Count - i); Kids![i] = kid!; }
            Count++;
        }

        public void RemoveAt(int i)
        {
            Count--;
            Array.Copy(Keys, i + 1, Keys, i, Count - i);
            Keys[Count] = default!;
            if (Values != null) { Array.Copy(Values, i + 1, Values, i, Count - i); Values[Count] = default!; }
            else { Array.Copy(Kids!, i + 1, Kids!, i, Count - i); Kids![Count] = null!; }
        }

        /// <summary>Moves everything from position i on into a new node.</summary>
        public Node Split(int i)
        {
            var n = new Node(Token, Max, Values != null) { Count = Count - i };
            Array.Copy(Keys, i, n.Keys, 0, n.Count);
            Array.Clear(Keys, i, n.Count);
            if (Values != null) { Array.Copy(Values, i, n.Values!, 0, n.Count); Array.Clear(Values, i, n.Count); }
            else { Array.Copy(Kids!, i, n.Kids!, 0, n.Count); Array.Clear(Kids!, i, n.Count); }
            Count = i;
            return n;
        }
    }

    private Node? _root;
    private object _token;
    public int Count { get; private set; }

    public CowTree(object token) => _token = token;

    public CowTree<TKey, TValue, TComparer> Fork(object token) => new(token) { _root = _root, Count = Count };

    // The first position whose key is not below the given one
    private static int LowerBound(Node n, TKey key, out bool found)
    {
        int lo = 0, hi = n.Count;
        found = false;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            var c = default(TComparer).Compare(n.Keys[mid], key);
            if (c < 0) lo = mid + 1;
            else
            {
                if (c == 0) found = true;
                hi = mid;
            }
        }
        return lo;
    }

    private static int ChildOf(Node n, TKey key)
    {
        int lo = 1, hi = n.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (default(TComparer).Compare(n.Keys[mid], key) <= 0) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }

    public bool TryGet(TKey key, out TValue value)
    {
        var n = _root;
        while (n is { Values: null }) n = n.Kids![ChildOf(n, key)];
        if (n != null)
        {
            var i = LowerBound(n, key, out var found);
            if (found) { value = n.Values[i]; return true; }
        }
        value = default!;
        return false;
    }

    /// <summary>Adds or replaces an entry.</summary>
    public void Set(TKey key, TValue value)
    {
        if (_root == null)
        {
            _root = new Node(_token, 8, true);
            _root.InsertAt(0, key, value, null);
            Count = 1;
            return;
        }
        if (_root.Token != _token) _root = _root.Copy(_token);
        var split = Set(_root, key, value, out var splitKey);
        if (split == null) return;
        var root = new Node(_token, 8, false);
        root.InsertAt(0, _root.Keys[0], default!, _root);
        root.InsertAt(1, splitKey, default!, split);
        _root = root;
    }

    private Node? Set(Node n, TKey key, TValue value, out TKey splitKey)
    {
        splitKey = default!;
        int i;
        if (n.Values != null)
        {
            i = LowerBound(n, key, out var found);
            if (found) { n.Values[i] = value; n.Keys[i] = key; return null; }
            Count++;
            if (n.Count < Max) { n.InsertAt(i, key, value, null); return null; }
            // Rising keys fill nodes completely
            var at = i == Max ? Max : Max / 2;
            var right = n.Split(at);
            if (i >= at) right.InsertAt(i - at, key, value, null);
            else n.InsertAt(i, key, value, null);
            splitKey = right.Keys[0];
            return right;
        }
        i = ChildOf(n, key);
        var kid = n.Kids![i];
        if (kid.Token != _token) n.Kids[i] = kid = kid.Copy(_token);
        var added = Set(kid, key, value, out var addedKey);
        if (added == null) return null;
        if (n.Count < Max) { n.InsertAt(i + 1, addedKey, default!, added); return null; }
        var middle = i + 1 == Max ? Max - 1 : Max / 2;
        var next = n.Split(middle);
        if (i + 1 >= middle && i + 1 - middle > 0) next.InsertAt(i + 1 - middle, addedKey, default!, added);
        else n.InsertAt(i + 1, addedKey, default!, added);
        splitKey = next.Keys[0];
        return next;
    }

    public bool Remove(TKey key)
    {
        if (_root == null) return false;
        if (_root.Token != _token) _root = _root.Copy(_token);
        if (!Remove(_root, key)) return false;
        Count--;
        while (_root is { Values: null, Count: 1 }) _root = _root.Kids![0];
        if (_root.Count == 0) _root = null;
        return true;
    }

    // Nodes disappear when empty, and are not merged before that
    private bool Remove(Node n, TKey key)
    {
        if (n.Values != null)
        {
            var i = LowerBound(n, key, out var found);
            if (found) n.RemoveAt(i);
            return found;
        }
        var at = ChildOf(n, key);
        var kid = n.Kids![at];
        if (kid.Token != _token) n.Kids[at] = kid = kid.Copy(_token);
        if (!Remove(kid, key)) return false;
        if (kid.Count == 0) n.RemoveAt(at);
        return true;
    }

    public void Clear()
    {
        _root = null;
        Count = 0;
    }

    /// <summary>A position in one version of the tree. Moves both ways.</summary>
    public struct Cursor
    {
        private readonly (Node Node, int Index)[] _path;
        private int _depth;
        private Node? _leaf;
        private int _index;

        internal Cursor(CowTree<TKey, TValue, TComparer> tree, TKey from, bool hasFrom, bool atEnd)
        {
            _path = new (Node, int)[12];
            var n = tree._root;
            while (n is { Values: null })
            {
                var i = atEnd ? n.Count - 1 : hasFrom ? ChildOf(n, from) : 0;
                _path[_depth++] = (n, i);
                n = n.Kids![i];
            }
            _leaf = n;
            _index = n == null ? 0 : atEnd ? n.Count : hasFrom ? LowerBound(n, from, out _) : 0;
            _index--;
        }

        public readonly TKey Key => _leaf!.Keys[_index];
        public readonly TValue Value => _leaf!.Values![_index];

        public bool Next()
        {
            if (_leaf == null) return false;
            if (++_index < _leaf.Count) return true;
            while (_depth > 0)
            {
                ref var top = ref _path[_depth - 1];
                if (++top.Index >= top.Node.Count) { _depth--; continue; }
                var n = top.Node.Kids![top.Index];
                while (n.Values == null) { _path[_depth++] = (n, 0); n = n.Kids![0]; }
                _leaf = n;
                _index = 0;
                return true;
            }
            _leaf = null;
            return false;
        }

        /// <summary>From a cursor opened at the end, or before the entry to start under.</summary>
        public bool Previous()
        {
            if (_leaf == null) return false;
            if (_index >= 0 && _index < _leaf.Count) { if (_index-- > 0) return true; }
            else if (_index == _leaf.Count) { _index--; return true; }
            while (_depth > 0)
            {
                ref var top = ref _path[_depth - 1];
                if (--top.Index < 0) { _depth--; continue; }
                var n = top.Node.Kids![top.Index];
                while (n.Values == null) { _path[_depth++] = (n, n.Count - 1); n = n.Kids![n.Count - 1]; }
                _leaf = n;
                _index = n.Count - 1;
                return true;
            }
            _leaf = null;
            return false;
        }

        /// <summary>Makes <see cref="Previous"/> return the last entry first.</summary>
        internal void PastLast() { if (_leaf != null) _index = _leaf.Count; }
    }

    /// <summary>Before the first entry. Move with Next.</summary>
    public Cursor First() => new(this, default!, false, false);
    /// <summary>Before the first entry that is not below the key. Move with Next.</summary>
    public Cursor Seek(TKey from) => new(this, from, true, false);
    /// <summary>After the last entry. Move with Previous.</summary>
    public Cursor Last()
    {
        var c = new Cursor(this, default!, false, true);
        c.PastLast();
        return c;
    }
}

internal readonly struct LongComparer : IComparer<long>
{
    public int Compare(long x, long y) => x.CompareTo(y);
}

/// <summary>Compares as many values as the shorter key has; when those are equal, the shorter key comes first.</summary>
internal readonly struct KeyComparer : IComparer<SqlValue[]>
{
    public int Compare(SqlValue[]? x, SqlValue[]? y)
    {
        var n = Math.Min(x!.Length, y!.Length);
        for (var i = 0; i < n; i++)
        {
            var c = SqlValue.Order(x[i], y[i]);
            if (c != 0) return c;
        }
        return x.Length.CompareTo(y.Length);
    }
}

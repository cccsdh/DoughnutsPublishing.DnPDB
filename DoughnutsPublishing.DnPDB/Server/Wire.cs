using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

internal enum Request : byte
{
    Open, End, Begin, Commit, Rollback, Save, RollbackTo, Release, Execute, Fetch, Drop, Lock, Unlock, Exists, Create, Delete, Fail,
    /// <summary>The next result of a batch.</summary>
    Next,
    /// <summary>Stops the request that has the same number. The only one that is sent while another one runs, and that has no answer.</summary>
    Cancel
}

/// <summary>After each row: whether another one follows, the rows have ended, there are more to fetch, or an error came instead.</summary>
internal enum Mark : byte { Row, End, More, Error }

/// <summary>
/// What client and server send each other: a length of four bytes, and then that many bytes. A request has a number, a <see cref="Request"/>
/// and arguments. An answer has whether there is a transaction, whether the request
/// succeeded, and then results or an error.
/// </summary>
internal static class Wire
{
    public const int DefaultPort = 9193;
    /// <summary>Changes whenever the messages do. Client and server must have the same.</summary>
    public const ushort Version = 3;
    /// <summary>Starts every connection, so that anything else, such as a web browser, is turned away at once.</summary>
    public static ReadOnlySpan<byte> Hello => "DnPDB\0"u8;
    public const int HelloLength = 8;
    /// <summary>The longest message before the password is checked.</summary>
    public const int Short = 1024;

    /// <summary>A message in the making. The first four bytes are kept for its length.</summary>
    public sealed class Message
    {
        private readonly MemoryStream _bytes = new();
        public BinaryWriter Writer { get; }

        public Message()
        {
            Writer = new BinaryWriter(_bytes, Encoding.UTF8);
            Writer.Write(0);
        }

        public long Length => _bytes.Length;
        /// <summary>Forgets what was written after a point, or everything.</summary>
        public void Cut(long length = 4) { _bytes.SetLength(length); _bytes.Position = length; }

        /// <summary>Replaces the first byte after the length.</summary>
        public void First(bool value) => _bytes.GetBuffer()[4] = value ? (byte)1 : (byte)0;

        public ReadOnlyMemory<byte> Finish()
        {
            var n = checked((int)_bytes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(_bytes.GetBuffer(), n - 4);
            return _bytes.GetBuffer().AsMemory(0, n);
        }
    }

    // The buffer grows with what arrives, not with what the length promises
    private const int Step = 1 << 20;

    public static async Task<BinaryReader> ReadAsync(Stream s, int limit, CancellationToken cancel)
    {
        var head = new byte[4];
        await s.ReadExactlyAsync(head, cancel).ConfigureAwait(false);
        var length = Length(head, limit);
        var data = new byte[Math.Min(length, Step)];
        for (var at = 0; at < length;)
        {
            if (at == data.Length) Array.Resize(ref data, (int)Math.Min(length, data.Length * 2L));
            await s.ReadExactlyAsync(data.AsMemory(at), cancel).ConfigureAwait(false);
            at = data.Length;
        }
        return Reader(data);
    }

    public static BinaryReader Read(Stream s, int limit = int.MaxValue)
    {
        Span<byte> head = stackalloc byte[4];
        s.ReadExactly(head);
        var length = Length(head, limit);
        var data = new byte[Math.Min(length, Step)];
        for (var at = 0; at < length;)
        {
            if (at == data.Length) Array.Resize(ref data, (int)Math.Min(length, data.Length * 2L));
            s.ReadExactly(data.AsSpan(at));
            at = data.Length;
        }
        return Reader(data);
    }

    private static BinaryReader Reader(byte[] data) => new(new MemoryStream(data), Encoding.UTF8);

    private static int Length(ReadOnlySpan<byte> head, int limit)
    {
        var n = BinaryPrimitives.ReadInt32LittleEndian(head);
        return n >= 0 && n <= limit ? n : throw new InvalidDataException("The message has no valid length.");
    }

    public static void WriteDialect(BinaryWriter w, DnpDialect? d) => w.Write(d is { } id ? (byte)id : byte.MaxValue);
    public static DnpDialect? ReadDialect(BinaryReader r) => r.ReadByte() is var b && b == byte.MaxValue ? null : (DnpDialect)b;

    public static void Write(this BinaryWriter w, Exception ex)
    {
        var (state, position) = ex switch
        {
            DnpDbException e => (e.SqlState, e.Position),
            OperationCanceledException => ("57014", -1),
            _ => ("XX000", -1)
        };
        w.Write(state);
        w.Write(ex.Message);
        w.Write(position);
        w.Write((ex as DnpDbException)?.Number ?? 0);
        w.Write(ex is not DnpDbException { EndsBatch: false });
        w.Write((ex as DnpDbException)?.Detail ?? "");
        w.Write((ex as DnpDbException)?.Hint ?? "");
        var about = (ex as DnpDbException)?.About;
        w.Write(about != null);
        if (about != null) foreach (var s in new[] { about.Schema, about.Table, about.Column, about.Constraint }) w.Write(s ?? "");
        // So that the client can throw the same as without a server
        w.Write((byte)(ex switch { InvalidOperationException => 1, NotSupportedException => 2, ArgumentException => 3, _ => 0 }));
    }

    public static Exception ReadError(this BinaryReader r)
    {
        var (state, message, position, number, ends) = (r.ReadString(), r.ReadString(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean());
        var (detail, hint) = (r.ReadString(), r.ReadString());
        var about = r.ReadBoolean() ? new ErrorObject(Text(), Text(), Text(), Text()) : null;
        return r.ReadByte() switch
        {
            1 => new InvalidOperationException(message),
            2 => new NotSupportedException(message),
            3 => new ArgumentException(message),
            _ => DnpDbException.Remote(state, message, position, number, ends, detail.Length > 0 ? detail : null, hint.Length > 0 ? hint : null).For(about)
        };

        string? Text() => r.ReadString() is { Length: > 0 } s ? s : null;
    }

    // ---- Password. It is never sent: each side proves to the other that it knows it.

    public const int SaltLength = 16, NonceLength = 32;

    public static byte[] KeyOf(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, 200_000, HashAlgorithmName.SHA256, 32);

    public static byte[] Proof(byte[] key, string side, byte[] serverNonce, byte[] clientNonce) =>
        HMACSHA256.HashData(key, (byte[])[.. Encoding.UTF8.GetBytes(side), .. serverNonce, .. clientNonce]);
}

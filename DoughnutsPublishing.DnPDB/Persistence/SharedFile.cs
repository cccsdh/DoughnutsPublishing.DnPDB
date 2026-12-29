using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>A file that several processes have open, and a lock on it that the system takes back when a process ends, however it ends.</summary>
internal sealed partial class SharedFile : IDisposable
{
    public SafeFileHandle Handle { get; }

    private SharedFile(SafeFileHandle handle) => Handle = handle;

    public static SharedFile Open(string path)
    {
        if (OperatingSystem.IsWindows()) return new(File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete));
        // On Unix, .NET takes a lock of its own on every file that it opens, which would meet ours
        if (!File.Exists(path))
        {
            try { File.OpenHandle(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite).Dispose(); }
            catch (IOException) when (File.Exists(path)) { }
        }
        const int readWrite = 2;
        var closeOnExec = OperatingSystem.IsLinux() ? 0x80000 : 0x1000000;
        var file = OpenUnix(path, readWrite | closeOnExec);
        if (file < 0) throw new IOException($"Cannot open {path}: {Marshal.GetLastPInvokeErrorMessage()}");
        return new(new SafeFileHandle(file, true));
    }

    /// <summary>Takes the lock if it is free. Several may share it, or one has it alone.</summary>
    public bool TryLock(bool share = false)
    {
        if (!OperatingSystem.IsWindows()) return Flock(Handle, (share ? 1 : 2) | 4) == 0;
        var where = Where;
        return LockFileEx(Handle, share ? 1u : 3u, 0, 1, 0, ref where);
    }

    public void Unlock()
    {
        if (!OperatingSystem.IsWindows()) { Flock(Handle, 8); return; }
        var where = Where;
        UnlockFileEx(Handle, 0, 1, 0, ref where);
    }

    // On Windows nobody else can read or write what is locked, so it is a byte that no file has
    private static Place Where => new() { High = 0x4000_0000 };

    // OVERLAPPED
    [StructLayout(LayoutKind.Sequential)]
    private struct Place
    {
        public nint Internal, InternalHigh;
        public uint Low, High;
        public nint Event;
    }

    /// <summary>One attempt to lock a file that its holder may delete. Null if another has it.</summary>
    public static SharedFile? TryTake(string path)
    {
        var file = Open(path);
        try
        {
            if (file.TryLock())
            {
                // The holder before may have deleted this file while we waited, and another process made a new one with its name
                var mark = Guid.NewGuid().ToByteArray();
                RandomAccess.Write(file.Handle, mark, 0);
                using var named = Open(path);
                var found = new byte[16];
                if (RandomAccess.Read(named.Handle, found, 0) == 16 && found.AsSpan().SequenceEqual(mark)) return file;
            }
        }
        catch { file.Dispose(); throw; }
        file.Dispose();
        return null;
    }

    public void Dispose() => Handle.Dispose();

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockFileEx(SafeFileHandle file, uint flags, uint reserved, uint low, uint high, ref Place where);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnlockFileEx(SafeFileHandle file, uint reserved, uint low, uint high, ref Place where);

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(SafeFileHandle file, int operation);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenUnix(string path, int flags);
}

/// <summary>Memory that the processes with a database open have in common. Looking at it costs next to nothing.</summary>
internal sealed unsafe class Board : IDisposable
{
    public const int Size = 4096;
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private long* _at;

    public Board(SharedFile file)
    {
        _file = MemoryMappedFile.CreateFromFile(file.Handle, null, Size, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, true);
        _view = _file.CreateViewAccessor(0, Size);
        byte* at = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref at);
        _at = (long*)(at + _view.PointerOffset);
    }

    public bool Gone => _at == null;
    private ref long this[int i] => ref *(_at != null ? _at + i : throw new ObjectDisposedException(nameof(Board)));

    /// <summary>The last commit that all may read: the number of the snapshot, and where the log ends.</summary>
    public long State { get => Volatile.Read(ref this[0]); set => Volatile.Write(ref this[0], value); }
    /// <summary>Whether a writer is changing the files. If it is set and nobody has the write lock, that writer ended halfway.</summary>
    public bool Busy { get => Volatile.Read(ref this[1]) != 0; set { Volatile.Write(ref this[1], value ? 1 : 0); Interlocked.MemoryBarrier(); } }
    /// <summary>Where the log before this one ended, if the snapshot has the same content; else -1.</summary>
    public long Before { get => Volatile.Read(ref this[2]); set => Volatile.Write(ref this[2], value); }
    /// <summary>When a process last asked for its turn to write after waiting long.</summary>
    public long Wanted { get => Volatile.Read(ref this[3]); set => Volatile.Write(ref this[3], value); }
    /// <summary>Who wrote last.</summary>
    public long Writer { get => Volatile.Read(ref this[4]); set => Volatile.Write(ref this[4], value); }

    public void Dispose()
    {
        if (_at == null) return;
        _at = null;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
    }
}

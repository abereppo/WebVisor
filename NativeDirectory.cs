using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WherePath;

internal readonly record struct ScanItem(string Name, FileAttributes Attributes, long Size,
    long? Allocated, DateTime Accessed, DateTime Modified, DateTime Created, bool Redirect)
{
    public bool Folder => Attributes.HasFlag(FileAttributes.Directory);
}

internal static class NativeDirectory
{
    // FILE_ID_EXTD_DIR_INFO header, before the variable-length UTF-16 name.
    private const int NameOffset = 88;
    private const int ExtendedDirectory = 19;
    private const int FileListDirectory = 1;
    private const int OpenExisting = 3;
    private const int BackupSemantics = 0x02000000;
    private const int OpenReparsePoint = 0x00200000;
    private const uint ReparseMask = 0xFFFF0FFF;
    private const uint CloudReparseTag = 0x9000001A;

    public static IEnumerable<ScanItem> Read(string path, bool fileNames)
    {
        using var iterator = ReadNative(path, fileNames).GetEnumerator();
        bool available;
        bool fallback = false;
        try { available = iterator.MoveNext(); }
        catch (Win32Exception e) when (e.NativeErrorCode is 1 or 50 or 87 or 120 or 124)
        {
            fallback = true;
            available = false;
        }
        if (fallback)
        {
            foreach (var item in new FileSystemEnumerable<ScanItem>(path, (ref FileSystemEntry e) =>
                new(e.IsDirectory || fileNames ? e.FileName.ToString() : "", e.Attributes, e.Length,
                    e.IsDirectory || (e.Attributes & FileAttributes.ReparsePoint) != 0 ? null : ReadAllocation(e.ToFullPath()),
                    e.LastAccessTimeUtc.UtcDateTime, e.LastWriteTimeUtc.UtcDateTime, e.CreationTimeUtc.UtcDateTime,
                    (e.Attributes & FileAttributes.ReparsePoint) != 0),
                new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                yield return item;
            yield break;
        }
        while (available)
        {
            yield return iterator.Current;
            available = iterator.MoveNext();
        }
    }

    private static IEnumerable<ScanItem> ReadNative(string path, bool fileNames)
    {
        using SafeFileHandle handle = CreateFile(ExtendedPath(path), FileListDirectory, 7,
            IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (GetFileInformationByHandleEx(handle, ExtendedDirectory, buffer, (uint)buffer.Length))
            {
                int cursor = 0;
                do
                {
                    ScanItem? item = Decode(buffer, ref cursor, fileNames);
                    if (item is ScanItem value) yield return value;
                }
                while (cursor != 0);
            }
            int error = Marshal.GetLastWin32Error();
            if (error != 18) throw new Win32Exception(error);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static ScanItem? Decode(byte[] buffer, ref int cursor, bool fileNames)
    {
        var record = buffer.AsSpan(cursor);
        if (record.Length < NameOffset) throw new IOException("Registro de diretório truncado.");
        int next = BinaryPrimitives.ReadInt32LittleEndian(record);
        int length = BinaryPrimitives.ReadInt32LittleEndian(record[60..]);
        if (length is < 2 or > 65534 || (length & 1) != 0 || length > record.Length - NameOffset ||
            next != 0 && (next < NameOffset + length || next > record.Length - NameOffset))
            throw new IOException("Registro de diretório inválido.");
        cursor = next == 0 ? 0 : cursor + next;
        var name = MemoryMarshal.Cast<byte, char>(record.Slice(NameOffset, length));
        if (name.SequenceEqual(".") || name.SequenceEqual("..")) return null;
        var attributes = (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(record[56..]);
        uint tag = BinaryPrimitives.ReadUInt32LittleEndian(record[68..]);
        bool folder = (attributes & FileAttributes.Directory) != 0;
        bool metadata = fileNames;
        return new(folder || fileNames ? name.ToString() : "", attributes,
            BinaryPrimitives.ReadInt64LittleEndian(record[40..]),
            BinaryPrimitives.ReadInt64LittleEndian(record[48..]),
            metadata ? Time(record[16..]) : default, metadata ? Time(record[24..]) : default,
            metadata ? Time(record[8..]) : default,
            (attributes & FileAttributes.ReparsePoint) != 0 && tag != 0x80000017 && (tag & ReparseMask) != CloudReparseTag);
    }

    private static DateTime Time(ReadOnlySpan<byte> data)
    {
        long value = BinaryPrimitives.ReadInt64LittleEndian(data);
        return value is > 0 and <= 2650467743999999999L ? DateTime.FromFileTimeUtc(value) : default;
    }

    private static long? ReadAllocation(string path)
    {
        const int ReadAttributes = 0x80;
        const int StandardInfo = 1;
        using SafeFileHandle handle = CreateFile(ExtendedPath(path), ReadAttributes, 7, IntPtr.Zero,
            OpenExisting, OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        byte[] result = ArrayPool<byte>.Shared.Rent(24);
        try
        {
            return GetFileInformationByHandleEx(handle, StandardInfo, result, 24)
                ? BinaryPrimitives.ReadInt64LittleEndian(result) : null;
        }
        finally { ArrayPool<byte>.Shared.Return(result); }
    }

    internal static string ExtendedPath(string path) =>
        path.StartsWith(@"\\?\") ? path : path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    internal static string? NormalizedLocalPath(string path)
    {
        using var handle = CreateFile(ExtendedPath(path), 0, 7,
            IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        var buffer = new StringBuilder(260);
        uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity && length <= 32768)
        {
            buffer.EnsureCapacity((int)length);
            length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (length < 7 || length >= buffer.Capacity) return null;
        string result = buffer.ToString();
        return result.StartsWith(@"\\?\", StringComparison.Ordinal) && result[5] == ':' ? result[4..] : null;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, int access, int sharing, IntPtr security,
        int disposition, int flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind,
        [Out] byte[] buffer, uint size);
}

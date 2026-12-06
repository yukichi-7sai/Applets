using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace at365.Frame;

internal static class TileFileStamp
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { public long Creation, Access, Write, Change; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IdInfo { public ulong Volume, Low, High; }

    [DllImport("kernel32", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadBasic(SafeFileHandle handle, int type, out BasicInfo info, uint size);
    [DllImport("kernel32", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadId(SafeFileHandle handle, int type, out IdInfo info, uint size);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder name, uint length, uint flags);

    internal static string? Inspect(string path)
    {
        try {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Inspect(path, handle);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string? Inspect(string path, SafeFileHandle handle)
    {
        TileDimensions.Attributes.Add(1);
        if (!ReadId(handle, 18, out var id, (uint)Marshal.SizeOf<IdInfo>()) || (id.Low | id.High) == 0 ||
            !ReadBasic(handle, 0, out var info, (uint)Marshal.SizeOf<BasicInfo>()) || info.Change <= 0 ||
            ((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
        var final = new StringBuilder(path.Length + 16);
        var length = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity) return null;
        var resolved = final.ToString();
        var normal = resolved.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + resolved[8..] :
            resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ? resolved[4..] : resolved;
        if (!string.Equals(path, normal, StringComparison.Ordinal)) return null;
        try {
            return FormattableString.Invariant($"{id.Volume:x16}.{id.Low:x16}.{id.High:x16}.{RandomAccess.GetLength(handle)}.{info.Write}.{info.Change}");
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }
}

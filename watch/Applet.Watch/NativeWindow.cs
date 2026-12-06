using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Applets.Watch;

internal static class NativeWindow
{
    public const int ExStyleIndex = -20;
    public const int OverlayStyles = 0x00000020 | 0x00000080 | 0x08000000; // transparent / toolwindow / noactivate
    private const uint ProcessSnapshot = 0x00000002;
    private const uint RootOwner = 3;
    private const uint NoSizeOrActivation = 0x0001 | 0x0004 | 0x0010; // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
    private static readonly nint Topmost = new(-1);
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] public static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint hwnd);
    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId, ThreadCount, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    public static uint ParentProcessId()
    {
        using var snapshot = CreateToolhelp32Snapshot(ProcessSnapshot, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), Executable = "" };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry)) return 0;
        do {
            if (entry.ProcessId == (uint)Environment.ProcessId) return entry.ParentProcessId;
        } while (Process32NextW(snapshot, ref entry));
        return 0;
    }

    public static nint ForegroundWindowOf(uint processId)
    {
        var foreground = GetForegroundWindow();
        if (processId == 0 || GetWindowThreadProcessId(foreground, out var foregroundProcess) == 0 || foregroundProcess != processId) return 0;
        var root = GetAncestor(foreground, RootOwner);
        return GetWindowThreadProcessId(root, out var rootProcess) != 0 && rootProcess == processId && IsWindowVisible(root) && !IsIconic(root) ? root : 0;
    }

    public static void CenterDialog(nint hwnd, nint owner)
    {
        if (!GetWindowRect(hwnd, out var dialog)) return;
        var screen = owner == 0 ? System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position) : System.Windows.Forms.Screen.FromHandle(owner);
        var work = screen.WorkingArea;
        var anchor = owner != 0 && GetWindowRect(owner, out var parent)
            ? parent : new Rect { Left = work.Left, Top = work.Top, Right = work.Right, Bottom = work.Bottom };
        var width = dialog.Right - dialog.Left;
        var height = dialog.Bottom - dialog.Top;
        var x = Math.Clamp(anchor.Left + (anchor.Right - anchor.Left - width) / 2, work.Left, Math.Max(work.Left, work.Right - width));
        var y = Math.Clamp(anchor.Top + (anchor.Bottom - anchor.Top - height) / 2, work.Top, Math.Max(work.Top, work.Bottom - height));
        SetWindowPos(hwnd, 0, x, y, 0, 0, NoSizeOrActivation);
    }
    public static void Overlay(nint hwnd)
    {
        SetWindowLong(hwnd, ExStyleIndex, GetWindowLong(hwnd, ExStyleIndex) | OverlayStyles);
        if (!SetWindowPos(hwnd, Topmost, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002 | 0x0020)) throw new Win32Exception();
    }
    public static void Move(nint hwnd, PixelBounds bounds)
    {
        if (!SetWindowPos(hwnd, Topmost, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010 | 0x0200)) throw new Win32Exception();
    }
}

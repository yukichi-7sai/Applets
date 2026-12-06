using System.Runtime.InteropServices;
using System.Windows.Media;

namespace Applets.Watch;

internal sealed class NativeColorDialog
{
    private const uint InitializeDialog = 0x0110; // WM_INITDIALOG
    private const uint CloseWindow = 0x0010; // WM_CLOSE
    private const uint FullColorDialog = 0x0001 | 0x0002 | 0x0010; // CC_RGBINIT | CC_FULLOPEN | CC_ENABLEHOOK
    private nint handle;

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorChoice
    {
        public uint Size;
        public nint Owner;
        public nint Instance;
        public uint Result;
        public nint CustomColors;
        public uint Flags;
        public nint CustomData, Hook, Template;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nuint ColorHook(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("comdlg32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChooseColorW(ref ColorChoice choice);
    [DllImport("comdlg32.dll")] private static extern uint CommDlgExtendedError();
    [DllImport("user32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    public string? Show(nint owner, Color initialColor)
    {
        ColorHook hook = (hwnd, message, _, _) => {
            if (message == InitializeDialog) {
                handle = hwnd;
                NativeWindow.CenterDialog(hwnd, owner);
            }
            return 0;
        };

        var customColors = new uint[16];
        Array.Fill(customColors, 0x00FFFFFFu);
        var pinned = GCHandle.Alloc(customColors, GCHandleType.Pinned);
        try {
            var choice = new ColorChoice {
                Size = (uint)Marshal.SizeOf<ColorChoice>(),
                Owner = owner,
                Result = (uint)(initialColor.R | (initialColor.G << 8) | (initialColor.B << 16)),
                CustomColors = pinned.AddrOfPinnedObject(),
                Flags = FullColorDialog,
                Hook = Marshal.GetFunctionPointerForDelegate(hook)
            };
            if (ChooseColorW(ref choice)) {
                var color = choice.Result;
                return $"#{color & 0xFF:X2}{(color >> 8) & 0xFF:X2}{(color >> 16) & 0xFF:X2}";
            }
            var error = CommDlgExtendedError();
            if (error != 0) throw new InvalidOperationException($"ChooseColorW failed with 0x{error:X4}.");
            return null;
        } finally {
            handle = 0;
            pinned.Free();
            GC.KeepAlive(hook);
        }
    }

    public void Close()
    {
        if (handle != 0) PostMessageW(handle, CloseWindow, 0, 0);
    }
}

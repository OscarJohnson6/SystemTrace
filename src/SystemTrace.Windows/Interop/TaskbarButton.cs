using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SystemTrace.Windows.Interop;

[SupportedOSPlatform("windows")]
public static partial class TaskbarButton
{
    /// <summary>
    /// Ends the red highlight Windows gives a window that opened while the user was already working in another one.
    /// In a program that looks for crashes, it reads as "something is wrong".
    /// </summary>
    public static void StopFlashing(nint window)
    {
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = window };
        FlashWindowEx(ref info);
    }

    // https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-flashwinfo; Flags 0 is FLASHW_STOP.
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(ref FlashInfo info);
}

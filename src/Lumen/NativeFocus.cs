using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Lumen;

static partial class NativeFocus
{
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hWnd, int cmd);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int index, nint value);

    /// <summary>
    /// Stops Windows drawing its own caption buttons. With the frame extended for Mica it still paints them
    /// under Lumen's own buttons, where they show through the translucent backdrop as a ghost.
    /// </summary>
    public static void HideSystemCaptionButtons(nint hWnd)
    {
        const int GWL_STYLE = -16;
        const nint WS_SYSMENU = 0x00080000;
        SetWindowLongPtr(hWnd, GWL_STYLE, GetWindowLongPtr(hWnd, GWL_STYLE) & ~WS_SYSMENU);
    }

    public static void BringExisting(string name)
    {
        var me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                if (p.Id == me || p.MainWindowHandle == 0) continue;
                ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                SetForegroundWindow(p.MainWindowHandle);
                return;
            }
        }
    }

    /// <summary>No sleep while a picture is being drawn; normal again afterwards.</summary>
    public static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000001u : 0x80000000u); // CONTINUOUS | SYSTEM_REQUIRED

    /// <summary>Done while Lumen is in the background: the taskbar button blinks until it is opened.</summary>
    public static void Flash(System.Windows.Window w)
    {
        var info = new FLASHWINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FLASHWINFO>(),
            hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle,
            dwFlags = 0x2 | 0xC, // TRAY | TIMERNOFG
        };
        FlashWindowEx(ref info);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool FlashWindowEx(ref FLASHWINFO info);
}

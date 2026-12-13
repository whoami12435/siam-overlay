using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using ThaiWindowTranslator.Models;

namespace ThaiWindowTranslator.Services;

public static class NativeWin32
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;

    public const uint GA_ROOT = 2;

    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_NOREPEAT = 0x4000;

    public const int VK_LBUTTON = 0x01;
    public const int VK_ESCAPE = 0x1B;
    public const uint VK_T = 0x54;
    public const uint VK_H = 0x48;
    public const uint VK_R = 0x52;

    public const uint PW_RENDERFULLCONTENT = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool AttachConsole(int dwProcessId);

    public const int ATTACH_PARENT_PROCESS = -1;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public Rectangle ToRectangle() => new(Left, Top, Math.Max(0, Right - Left), Math.Max(0, Bottom - Top));
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT Point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    public static void ConfigureOverlayWindow(IntPtr hwnd, out bool excludedFromCapture)
    {
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);

        // WDA_EXCLUDEFROMCAPTURE ensures Graphics.CopyFromScreen captures the underlying window
        // directly through our overlay without ever needing to hide/blink the overlay!
        excludedFromCapture = SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
    }

    public static Rectangle GetVisibleWindowBounds(IntPtr hwnd)
    {
        if ( hwnd == IntPtr.Zero || !IsWindow(hwnd) )
            return Rectangle.Empty;

        if ( DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT dwmRect, Marshal.SizeOf<RECT>()) == 0 )
        {
            if ( dwmRect.Width > 0 && dwmRect.Height > 0 )
                return dwmRect.ToRectangle();
        }

        if ( GetWindowRect(hwnd, out RECT winRect) )
        {
            return winRect.ToRectangle();
        }

        return Rectangle.Empty;
    }

    public static string GetWindowTitle(IntPtr hwnd)
    {
        int len = GetWindowTextLength(hwnd);
        if ( len <= 0 ) return string.Empty;
        var sb = new StringBuilder(len + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    public static List<WindowInfo> GetOpenWindows(HashSet<IntPtr>? ignoreHwnds = null)
    {
        var list = new List<WindowInfo>();
        int currentPid = Environment.ProcessId;

        EnumWindows((hWnd, lParam) =>
        {
            if ( ignoreHwnds != null && ignoreHwnds.Contains(hWnd) )
                return true;

            if ( !IsWindowVisible(hWnd) || IsIconic(hWnd) )
                return true;

            // Skip cloaked UWP/background shell windows
            if ( DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0 )
                return true;

            string title = GetWindowTitle(hWnd);
            if ( string.IsNullOrWhiteSpace(title) )
                return true;

            if ( title is "Program Manager" or "Windows Input Experience" or "Settings" )
                return true;

            var bounds = GetVisibleWindowBounds(hWnd);
            if ( bounds.Width < 120 || bounds.Height < 80 )
                return true;

            GetWindowThreadProcessId(hWnd, out uint pid);
            string procName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch
            {
                // Ignore access denied for elevated system processes
            }

            // Allow our built-in DemoGameWindow even though it's in the same process,
            // but skip our Main Control Window and Overlay Window (handled via ignoreHwnds).
            list.Add(new WindowInfo
            {
                Hwnd = hWnd,
                Title = title,
                ProcessName = procName,
                Bounds = bounds
            });

            return true;
        }, IntPtr.Zero);

        return list
            .OrderByDescending(w => w.Title.Contains("Eldoria", StringComparison.OrdinalIgnoreCase))
            .ThenBy(w => w.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static WindowInfo? GetWindowUnderCursor(HashSet<IntPtr> ignoreHwnds)
    {
        if ( !GetCursorPos(out POINT pt) )
            return null;

        IntPtr childHwnd = WindowFromPoint(pt);
        if ( childHwnd == IntPtr.Zero )
            return null;

        IntPtr rootHwnd = GetAncestor(childHwnd, GA_ROOT);
        if ( rootHwnd == IntPtr.Zero )
            rootHwnd = childHwnd;

        if ( ignoreHwnds.Contains(rootHwnd) )
            return null;

        string title = GetWindowTitle(rootHwnd);
        if ( string.IsNullOrWhiteSpace(title) )
            return null;

        var bounds = GetVisibleWindowBounds(rootHwnd);
        if ( bounds.Width < 50 || bounds.Height < 50 )
            return null;

        GetWindowThreadProcessId(rootHwnd, out uint pid);
        string procName = string.Empty;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
        }
        catch { }

        return new WindowInfo
        {
            Hwnd = rootHwnd,
            Title = title,
            ProcessName = procName,
            Bounds = bounds
        };
    }
}

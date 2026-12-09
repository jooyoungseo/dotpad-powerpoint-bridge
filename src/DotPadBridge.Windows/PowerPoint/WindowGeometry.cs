using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DotPadBridge.Windows.PowerPoint;

public enum FullscreenSource
{
    /// <summary>Geometry of the window handle reported by SlideShowWindow.HWND.</summary>
    HwndProperty,

    /// <summary>Geometry of PowerPoint's visible slide show window ("screenClass") found via Win32.</summary>
    WindowSearch,

    /// <summary>SlideShowWindow.IsFullScreen (no window geometry available).</summary>
    IsFullScreenProperty,
}

/// <summary>
/// Fullscreen from the real slide show window: visible, not minimized and covering its whole
/// monitor. Browser F11 logic is not reused. SlideShowWindow.HWND is not callable through late
/// binding on this 64-bit Office (MissingMemberException, recorded in
/// docs/reference/powerpoint-behaviour.txt), so the window is located by class name in
/// PowerPoint's process; IsFullScreen is the last fallback.
/// </summary>
public static class WindowGeometry
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder name, int max);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    public static bool CoversItsMonitor(nint hwnd)
    {
        if (hwnd == 0 || !IsWindowVisible(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out Rect window))
        {
            return false;
        }

        nint monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        const int slack = 2;
        return window.Left <= info.Monitor.Left + slack && window.Top <= info.Monitor.Top + slack
            && window.Right >= info.Monitor.Right - slack && window.Bottom >= info.Monitor.Bottom - slack;
    }

    /// <summary>Visible top-level "screenClass" windows (slide show windows) of POWERPNT.EXE.</summary>
    public static List<nint> SlideShowWindows()
    {
        var pids = Process.GetProcessesByName("POWERPNT").Select(p => (uint)p.Id).ToHashSet();
        var found = new List<nint>();
        var name = new StringBuilder(64);
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pids.Contains(pid) && IsWindowVisible(hwnd))
            {
                name.Clear();
                GetClassName(hwnd, name, name.Capacity);
                if (name.ToString() == "screenClass")
                {
                    found.Add(hwnd);
                }
            }

            return true;
        }, 0);
        return found;
    }

    /// <summary>
    /// Whether the given SlideShowWindow is full screen, and how that was decided.
    /// With several shows on screen the window search is ambiguous, so it falls back to
    /// IsFullScreen instead of guessing.
    /// </summary>
    public static (bool Fullscreen, FullscreenSource Source) Fullscreen(object slideShowWindow)
    {
        dynamic show = slideShowWindow;
        try
        {
            int hwnd = (int)show.HWND;
            if (hwnd != 0)
            {
                return (CoversItsMonitor(hwnd), FullscreenSource.HwndProperty);
            }
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or MissingMemberException)
        {
            // fall through
        }

        List<nint> windows = SlideShowWindows();
        if (windows.Count == 1)
        {
            return (CoversItsMonitor(windows[0]), FullscreenSource.WindowSearch);
        }

        try
        {
            return (ComInterop.IsTrue((object)show.IsFullScreen), FullscreenSource.IsFullScreenProperty);
        }
        catch (COMException)
        {
            return (false, FullscreenSource.IsFullScreenProperty);
        }
    }
}

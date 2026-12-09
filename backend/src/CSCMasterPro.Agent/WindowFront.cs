using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CSCMasterPro.Agent;

/// Brings the e-Sevai robot's visible Edge window to the front. Windows does not let a background
/// program take focus, so the window would stay hidden behind the app's own browser; this finds the
/// window that appeared when the robot opened it (or the one found before) and raises it.
internal static class WindowFront
{
    private static IntPtr _robotWindow;

    /// Runs <paramref name="open"/> (which opens or re-shows the robot's window), then raises that window.
    public static async Task AroundAsync(Func<Task> open)
    {
        var before = EdgeWindows();
        // The robot's hidden window is parked far off-screen: that is the one to bring forward.
        var parked = before.FirstOrDefault(IsParkedOffscreen);
        if (parked != IntPtr.Zero) _robotWindow = parked;
        await open();
        if (parked != IntPtr.Zero)
        {
            await Task.Delay(300);   // the browser moves it onto the screen
            if (IsWindow(parked)) Raise(parked);
            return;
        }
        // The new window takes a moment to appear.
        for (var i = 0; i < 20; i++)
        {
            var fresh = EdgeWindows().Except(before).ToList();
            if (fresh.Count > 0) { _robotWindow = fresh[0]; break; }
            if (i >= 4 && IsWindow(_robotWindow)) break;
            await Task.Delay(250);
        }
        if (IsWindow(_robotWindow)) Raise(_robotWindow);
    }

    private static HashSet<IntPtr> EdgeWindows()
    {
        var set = new HashSet<IntPtr>();
        foreach (var p in Process.GetProcessesByName("msedge"))
        {
            try { if (p.MainWindowHandle != IntPtr.Zero) set.Add(p.MainWindowHandle); }
            catch { /* the process ended */ }
            finally { p.Dispose(); }
        }
        return set;
    }

    private static bool IsParkedOffscreen(IntPtr window) => GetWindowRect(window, out var r) && r.Left <= -30000;

    private static void Raise(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
        else ShowWindow(window, SW_SHOW);
        // A background process may not take focus unless it shares the input queue of the window now in front.
        var front = GetForegroundWindow();
        var frontThread = GetWindowThreadProcessId(front, out _);
        var thisThread = GetCurrentThreadId();
        var attached = frontThread != 0 && frontThread != thisThread && AttachThreadInput(thisThread, frontThread, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached) AttachThreadInput(thisThread, frontThread, false);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
    private const int SW_SHOW = 5, SW_RESTORE = 9;
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}

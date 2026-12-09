using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CSCMasterPro.Infrastructure.Robots;

/// Hides and shows the windows of the robot's Edge (the Shop Agent, on Windows). A hidden window has no
/// taskbar button and is not on the screen, yet the page works as usual (clicks, pictures, pop-up forms).
/// "Show" reveals the very same windows, so the e-Sevai login is kept.
public interface IBrowserWindows
{
    /// Called just before the robot starts its browser: remembers which Edge processes already exist.
    void BeforeLaunch();
    /// Called after the browser started: the new Edge processes are the robot's. hidden: keep its windows hidden.
    void AfterLaunch(bool hidden);
    /// Hide the robot's windows again (and any new one that opens).
    void Hide();
    /// Show the robot's windows and bring them to the front.
    void Reveal();
}

public sealed class WindowsBrowserWindows : IBrowserWindows, IDisposable
{
    private readonly object _gate = new();
    private HashSet<int> _before = [];
    private HashSet<int> _pids = [];
    private readonly HashSet<IntPtr> _hiddenByUs = [];
    private bool _hidden;
    private Timer? _timer;

    public void BeforeLaunch() => _before = EdgePids();

    public void AfterLaunch(bool hidden)
    {
        lock (_gate)
        {
            _pids = EdgePids();
            _pids.ExceptWith(_before);
            _hidden = hidden;
            _timer ??= new Timer(_ => Tick(), null, 50, 100);
        }
        if (hidden) Tick();
    }

    public void Hide() { lock (_gate) _hidden = true; Tick(); }

    public void Reveal()
    {
        IntPtr[] windows;
        lock (_gate) { _hidden = false; windows = [.. _hiddenByUs]; _hiddenByUs.Clear(); }
        IntPtr last = IntPtr.Zero;
        foreach (var w in windows)
            if (IsWindow(w)) { ShowWindow(w, SW_SHOW); last = w; }
        // Also any robot window that was open but never hidden by us.
        foreach (var w in RobotWindows()) last = w;
        if (last != IntPtr.Zero) Raise(last);
    }

    private void Tick()
    {
        try
        {
            lock (_gate)
            {
                if (!_hidden || _pids.Count == 0) return;
                foreach (var w in RobotWindows())
                {
                    ShowWindow(w, SW_HIDE);
                    _hiddenByUs.Add(w);
                }
            }
        }
        catch { /* a window closed while we looked */ }
    }

    /// The robot browser's top-level windows that are on screen now.
    private List<IntPtr> RobotWindows()
    {
        var found = new List<IntPtr>();
        HashSet<int> pids;
        lock (_gate) pids = _pids;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pids.Contains((int)pid) && IsWindowVisible(h) && GetWindow(h, GW_OWNER) == IntPtr.Zero) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static HashSet<int> EdgePids()
    {
        var set = new HashSet<int>();
        foreach (var p in Process.GetProcessesByName("msedge"))
        {
            try { set.Add(p.Id); } finally { p.Dispose(); }
        }
        return set;
    }

    private static void Raise(IntPtr window)
    {
        if (IsIconic(window)) ShowWindow(window, SW_RESTORE);
        // A background process may not take focus unless it shares the input queue of the window now in front.
        var front = GetForegroundWindow();
        var frontThread = GetWindowThreadProcessId(front, out _);
        var thisThread = GetCurrentThreadId();
        var attached = frontThread != 0 && frontThread != thisThread && AttachThreadInput(thisThread, frontThread, true);
        try { BringWindowToTop(window); SetForegroundWindow(window); }
        finally { if (attached) AttachThreadInput(thisThread, frontThread, false); }
    }

    public void Dispose() => _timer?.Dispose();

    private const int SW_HIDE = 0, SW_SHOW = 5, SW_RESTORE = 9, GW_OWNER = 4;
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}

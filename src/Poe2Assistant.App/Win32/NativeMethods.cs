using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Poe2Assistant.App.Win32;

/// <summary>The few Win32 calls the overlay needs. Nothing here touches the game process except reading its window rectangle.</summary>
static partial class NativeMethods
{
    const int GWL_EXSTYLE = -20;
    const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_NOREPEAT = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint hwnd, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [LibraryImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(nint hwnd, int id);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")] public static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetDoubleClickTime();
    /// <summary>The player's double-click time (Windows mouse settings).</summary>
    public static int DoubleClickMs => (int)GetDoubleClickTime();
    [LibraryImport("user32.dll")] public static partial uint GetClipboardSequenceNumber();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint hwnd, out RECT rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint hwnd, ref POINT p);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    /// <summary>The cursor in screen pixels (read only: nothing is sent to the game).</summary>
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GetCursorPos(out POINT p);

    const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;

    /// <summary>
    /// Hides one of our windows from screen capture (our own screen readers, screenshots, OBS) or shows it again.
    /// Windows 10 2004+; on older Windows the call fails and the window simply stays capturable.
    /// </summary>
    public static void ExcludeFromCapture(nint hwnd, bool on) => SetWindowDisplayAffinity(hwnd, on ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);

    /// <summary>Play mode: clicks pass through to the game. The overlay never takes focus either way.</summary>
    public static void SetClickThrough(nint hwnd, bool on)
    {
        var ex = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        ex = on ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)ex);
    }

    /// <summary>
    /// A see-through window over the game, once it has a handle: clicks as <paramref name="clickThrough"/> says, and drawn
    /// by the CPU. A few small tiles don't need a Direct3D device (memory on the graphics card the game could use).
    /// </summary>
    public static void OverGame(System.Windows.Window w, bool clickThrough)
    {
        SetClickThrough(new System.Windows.Interop.WindowInteropHelper(w).Handle, clickThrough);
        if (System.Windows.PresentationSource.FromVisual(w) is System.Windows.Interop.HwndSource { CompositionTarget: { } target })
            target.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
    }

    /// <summary>The PoE2 client area in screen pixels, or null when the game isn't running or is minimised.</summary>
    public static (nint Hwnd, RECT Rect)? FindGameWindow() => FindGameWindow(out _);

    /// <summary>As above; <paramref name="processSeen"/> says whether the game's process exists at all.</summary>
    public static (nint Hwnd, RECT Rect)? FindGameWindow(out bool processSeen)
    {
        lock (Search)
        {
            if (Search.Find(out processSeen) is not { } h || ClientRectOnScreen(h) is not { } r) return null;
            return (h, r);
        }
    }

    static readonly Poe2Assistant.Core.Advising.GameWindowSearch Search = new(VisibleTopWindows, ProcessName, AnyGameProcess, h => ClientRectOnScreen(h) is not null);

    static string? ProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; } // gone already
    }

    /// <summary>The slow, full process list: only when the game's window just went away.</summary>
    static bool AnyGameProcess()
    {
        var seen = false;
        foreach (var p in Process.GetProcesses())
            using (p) seen |= p.ProcessName.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase);
        return seen;
    }

    /// <summary>Visible, unowned top-level windows (what <see cref="Process.MainWindowHandle"/> picks from) and their process.</summary>
    static unsafe List<(nint Hwnd, uint Pid)> VisibleTopWindows()
    {
        var found = new List<(nint, uint)>();
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(found);
        try { EnumWindows(&Collect, System.Runtime.InteropServices.GCHandle.ToIntPtr(handle)); }
        finally { handle.Free(); }
        return found;
    }

    [UnmanagedCallersOnly]
    static int Collect(nint h, nint state)
    {
        if (IsWindowVisible(h) && GetWindow(h, GW_OWNER) == 0)
        {
            _ = GetWindowThreadProcessId(h, out var pid);
            ((List<(nint, uint)>)System.Runtime.InteropServices.GCHandle.FromIntPtr(state).Target!).Add((h, pid));
        }
        return 1; // keep going
    }

    const uint GW_OWNER = 4;
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint state);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint h);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint h, uint cmd);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint h, out uint pid);

    /// <summary>A window's client area in screen pixels; null when it is gone or minimised. Cheap: no process scan.</summary>
    public static RECT? ClientRectOnScreen(nint h)
    {
        if (h == 0 || IsIconic(h) || !GetClientRect(h, out var c)) return null;
        var origin = new POINT();
        ClientToScreen(h, ref origin);
        return new RECT { Left = origin.X, Top = origin.Y, Right = origin.X + c.Right, Bottom = origin.Y + c.Bottom };
    }
}

using System.Windows;
using System.Windows.Interop;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.App.Win32;

/// <summary>System-wide hotkeys via RegisterHotKey. Pressing one only notifies this app; nothing is sent to the game.</summary>
sealed class HotkeyManager : IDisposable
{
    readonly nint _hwnd;
    readonly HwndSource _source;
    readonly Dictionary<int, Action> _actions = [];
    int _nextId = 0xB000;

    public HotkeyManager(Window owner)
    {
        _hwnd = new WindowInteropHelper(owner).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source.AddHook(Hook);
    }

    /// <summary>Registers a hotkey; returns an error message instead of throwing when it is taken or invalid.</summary>
    public string? Register(string name, string gesture, Action onPressed)
    {
        try
        {
            var (mods, vk) = HotkeyGesture.Parse(gesture);
            var id = _nextId++;
            if (!NativeMethods.RegisterHotKey(_hwnd, id, mods | NativeMethods.MOD_NOREPEAT, vk))
                return $"Hotkey {gesture} ({name}) is already used by another program";
            _actions[id] = onPressed;
            return null;
        }
        catch (FormatException e) { return e.Message; }
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) NativeMethods.UnregisterHotKey(_hwnd, id);
        _actions.Clear();
    }

    nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && _actions.TryGetValue((int)wParam, out var action))
        {
            handled = true;
            action();
        }
        return 0;
    }

    public void Dispose() { UnregisterAll(); _source.RemoveHook(Hook); }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.App;

/// <summary>
/// Window themes (Settings → Theme). Each sets the Win* brushes the windows use; dark themes also restyle the controls
/// (Themes/Controls.xaml) and darken the title bar. The in-game overlay keeps its own look, made to read over the game.
/// </summary>
static partial class Themes
{
    sealed record Palette(string Bg, string Panel, string Text, string Dim, string Border, string Hover, string Pressed,
        string Accent, string AccentText, string Error, bool Dark);

    static readonly Dictionary<string, Palette> Palettes = new()
    {
        ["Light"] = new("#FFFFFF", "#F3F3F3", "#1A1A1A", "#555555", "#ADADAD", "#E5F1FB", "#CCE4F7", "#0067C0", "#FFFFFF", "#B03A2E", false),
        ["Night"] = new("#1E1F24", "#2A2C33", "#E6E6E6", "#A3A7B0", "#41444D", "#363943", "#454955", "#D4A73A", "#1A1A1A", "#FF7A6B", true),
        ["Ember"] = new("#17110E", "#271C16", "#F2E4D0", "#B9A38B", "#4E3829", "#3A2A20", "#4C372A", "#E07B2C", "#1A1008", "#FF7A6B", true),
        ["Midnight"] = new("#0E1524", "#18223A", "#DCE5F5", "#95A5C2", "#2E3C5A", "#23304C", "#2F3F62", "#5AA9FF", "#0B1220", "#FF8A80", true),
    };

    static ResourceDictionary? _brushes, _controls;
    static bool _dark;

    /// <summary>Applies the theme named in Settings to the app and every open window.</summary>
    public static void Apply(string? setting)
    {
        var p = Palettes[ThemeNames.Resolve(setting, WindowsUsesLight())];
        _dark = p.Dark;
        var app = Application.Current;
        var brushes = new ResourceDictionary
        {
            ["WinBg"] = Brush(p.Bg), ["WinPanel"] = Brush(p.Panel), ["WinText"] = Brush(p.Text), ["WinDim"] = Brush(p.Dim),
            ["WinBorder"] = Brush(p.Border), ["WinHover"] = Brush(p.Hover), ["WinPressed"] = Brush(p.Pressed),
            ["WinAccent"] = Brush(p.Accent), ["WinAccentText"] = Brush(p.AccentText), ["WinError"] = Brush(p.Error),
        };
        if (_brushes is not null) app.Resources.MergedDictionaries.Remove(_brushes);
        app.Resources.MergedDictionaries.Add(_brushes = brushes);

        _controls ??= new ResourceDictionary { Source = new Uri("pack://application:,,,/Poe2Assistant;component/Themes/Controls.xaml") };
        var has = app.Resources.MergedDictionaries.Contains(_controls);
        if (p.Dark && !has) app.Resources.MergedDictionaries.Add(_controls);
        else if (!p.Dark && has) app.Resources.MergedDictionaries.Remove(_controls); // light: the stock Windows look

        foreach (Window w in app.Windows) TitleBar(w);
    }

    /// <summary>Called by each themed window after InitializeComponent.</summary>
    public static void Attach(Window w)
    {
        w.SetResourceReference(Window.BackgroundProperty, "WinBg");
        w.SetResourceReference(Window.ForegroundProperty, "WinText");
        w.SourceInitialized += (_, _) => TitleBar(w);
    }

    static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    static bool WindowsUsesLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0; }
        catch (Exception e) when (e is System.Security.SecurityException or IOException) { return true; }
    }

    // Windows 10 2004+ / 11: a dark title bar to match (DWMWA_USE_IMMERSIVE_DARK_MODE). Older Windows ignores it.
    static void TitleBar(Window w)
    {
        if (w.AllowsTransparency) return; // the overlay has no title bar
        var h = new WindowInteropHelper(w).Handle;
        if (h == 0) return;
        var on = _dark ? 1 : 0;
        _ = DwmSetWindowAttribute(h, 20, ref on, sizeof(int));
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}

namespace Poe2Assistant.Core;

/// <summary>The overlay follows the game: shown while PoE2's window exists, unless the player hid it.</summary>
public static class OverlayVisibility
{
    public const string TrayFlag = "--tray";

    public static bool ShouldShow(bool gameRunning, bool onlyWithGame, bool userHidden) =>
        !userHidden && (gameRunning || !onlyWithGame);

    /// <summary>Started by Windows at login (installer's "start with Windows"): stay in the tray, open no windows.</summary>
    public static bool StartedFromLogin(IEnumerable<string> args) =>
        args.Any(a => string.Equals(a, TrayFlag, StringComparison.OrdinalIgnoreCase));
}

using Poe2Assistant.Core;

namespace Poe2Assistant.Tests;

public class OverlayVisibilityTests
{
    [Theory]
    [InlineData(true, true, false, true)]    // game open: show
    [InlineData(false, true, false, false)]  // game closed, follow-the-game on: hide
    [InlineData(false, false, false, true)]  // follow-the-game off: always show
    [InlineData(true, true, true, false)]    // the player hid it (Alt+Shift+H): stays hidden
    public void Overlay_follows_the_game_unless_the_player_hid_it(bool gameRunning, bool onlyWithGame, bool userHidden, bool show) =>
        Assert.Equal(show, OverlayVisibility.ShouldShow(gameRunning, onlyWithGame, userHidden));

    [Fact]
    public void Tray_flag_starts_quietly() =>
        Assert.True(OverlayVisibility.StartedFromLogin(["--tray"]));
}

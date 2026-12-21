using Poe2Assistant.Core.Settings;

namespace Poe2Assistant.Tests;

public class HotkeyGestureTests
{
    [Theory]
    [InlineData("Alt+Shift+O", 0x1 | 0x4, 0x4F)]
    [InlineData("ctrl+alt+7", 0x2 | 0x1, 0x37)]
    [InlineData("Win+F12", 0x8, 0x7B)]
    [InlineData(" Shift + U ", 0x4, 0x55)]
    public void Parses_modifiers_and_key(string text, int mods, int vk) =>
        Assert.Equal(((uint)mods, (uint)vk), HotkeyGesture.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("Alt+Shift")]
    [InlineData("Alt+Banana")]
    [InlineData("O")]
    public void Rejects_bad_gestures(string text) => Assert.Throws<FormatException>(() => HotkeyGesture.Parse(text));
}

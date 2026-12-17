using TempoDesktop.Helpers;
using Xunit;

namespace TempoDesktop.Tests;

public class HotkeyParserTests
{
    [Fact]
    public void TryParse_PlayPauseHotkey_SucceedsWithExpectedModifiersAndVk()
    {
        // "Control+Alt+P"
        bool result = HotkeyParser.TryParse("Control+Alt+P", out uint modifiers, out uint vk);

        Assert.True(result);
        // Modifiers: Control (0x02) | Alt (0x01) | NoRepeat (0x4000) = 0x4003
        uint expectedModifiers = (uint)(HotkeyParser.FsModifiers.Control | HotkeyParser.FsModifiers.Alt | HotkeyParser.FsModifiers.NoRepeat);
        Assert.Equal(expectedModifiers, modifiers);
        Assert.Equal((uint)'P', vk);
    }

    [Fact]
    public void TryParse_NextHotkey_SucceedsWithVkRight()
    {
        // "Control+Alt+Right"
        bool result = HotkeyParser.TryParse("Control+Alt+Right", out uint modifiers, out uint vk);

        Assert.True(result);
        uint expectedModifiers = (uint)(HotkeyParser.FsModifiers.Control | HotkeyParser.FsModifiers.Alt | HotkeyParser.FsModifiers.NoRepeat);
        Assert.Equal(expectedModifiers, modifiers);
        Assert.Equal(0x27u, vk); // VK_RIGHT
    }

    [Fact]
    public void TryParse_PreviousHotkey_SucceedsWithVkLeft()
    {
        // "Control+Alt+Left"
        bool result = HotkeyParser.TryParse("Control+Alt+Left", out uint modifiers, out uint vk);

        Assert.True(result);
        uint expectedModifiers = (uint)(HotkeyParser.FsModifiers.Control | HotkeyParser.FsModifiers.Alt | HotkeyParser.FsModifiers.NoRepeat);
        Assert.Equal(expectedModifiers, modifiers);
        Assert.Equal(0x25u, vk); // VK_LEFT
    }

    [Fact]
    public void TryParse_CtrlShiftSpace_Succeeds()
    {
        bool result = HotkeyParser.TryParse("Ctrl+Shift+Space", out uint modifiers, out uint vk);

        Assert.True(result);
        uint expectedModifiers = (uint)(HotkeyParser.FsModifiers.Control | HotkeyParser.FsModifiers.Shift | HotkeyParser.FsModifiers.NoRepeat);
        Assert.Equal(expectedModifiers, modifiers);
        Assert.Equal(0x20u, vk); // VK_SPACE
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Control+Alt")]
    [InlineData("InvalidKeyName")]
    public void TryParse_InvalidHotkeys_ReturnsFalse(string invalidHotkey)
    {
        bool result = HotkeyParser.TryParse(invalidHotkey, out _, out _);
        Assert.False(result);
    }
}

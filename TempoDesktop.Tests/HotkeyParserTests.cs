using System.IO;
using System.Windows.Input;
using TempoDesktop.Helpers;
using TempoDesktop.Services;
using TempoDesktop.ViewModels;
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

    [Fact]
    public void SettingsViewModel_HotkeyStatus_ReflectsConflictActiveAndInvalid()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"tempo_hk_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var configService = new ConfigService(Path.Combine(tempDir, "config.json"));
            var vm = new SettingsViewModel(configService, isAutostartEnabledProvider: () => false);

            vm.UpdateHotkeyRegistrationStatuses(
                HotkeyRegisterStatus.ConflictInUse,
                HotkeyRegisterStatus.Registered,
                HotkeyRegisterStatus.Failed);

            Assert.Equal("Conflict (in use)", vm.PlayPauseHotkeyStatus);
            Assert.Equal("Active", vm.NextHotkeyStatus);
            Assert.Equal("Registration failed", vm.PreviousHotkeyStatus);

            vm.PreviousHotkey = "";
            Assert.Equal("Disabled", vm.PreviousHotkeyStatus);

            vm.PreviousHotkey = "NotAValidKey";
            Assert.Equal("Invalid format", vm.PreviousHotkeyStatus);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void TryFormatKeyGesture_FormatsValidCombosAndRejectsPlainTypingKeys()
    {
        Assert.True(HotkeyParser.TryFormatKeyGesture(ModifierKeys.Control | ModifierKeys.Alt, Key.P, out string ctrlAltP));
        Assert.Equal("Control+Alt+P", ctrlAltP);

        Assert.True(HotkeyParser.TryFormatKeyGesture(ModifierKeys.Control | ModifierKeys.Shift, Key.Right, out string ctrlShiftRight));
        Assert.Equal("Control+Shift+Right", ctrlShiftRight);

        Assert.True(HotkeyParser.TryFormatKeyGesture(ModifierKeys.None, Key.F8, out string f8));
        Assert.Equal("F8", f8);

        Assert.True(HotkeyParser.TryFormatKeyGesture(ModifierKeys.None, Key.MediaPlayPause, out string mediaPlay));
        Assert.Equal("MediaPlayPause", mediaPlay);

        Assert.False(HotkeyParser.TryFormatKeyGesture(ModifierKeys.None, Key.P, out _));
        Assert.False(HotkeyParser.TryFormatKeyGesture(ModifierKeys.Control, Key.LeftCtrl, out _));
    }

    [Fact]
    public void FormatDisplay_FormatsCleanKeycapLabels()
    {
        Assert.Equal("Ctrl + Alt + Right", HotkeyParser.FormatDisplay("Control+Alt+Right"));
        Assert.Equal("Not set", HotkeyParser.FormatDisplay(""));
    }
}

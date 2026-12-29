using System.Windows.Input;

namespace TempoDesktop.Helpers;

public static class HotkeyParser
{
    [Flags]
    public enum FsModifiers : uint
    {
        None = 0x0000,
        Alt = 0x0001,
        Control = 0x0002,
        Shift = 0x0004,
        Windows = 0x0008,
        NoRepeat = 0x4000
    }

    public static bool TryParse(string hotkeyString, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        if (string.IsNullOrWhiteSpace(hotkeyString))
            return false;

        string[] parts = hotkeyString.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return false;

        FsModifiers mod = FsModifiers.None;
        string keyPart = "";

        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            string lower = part.ToLowerInvariant();

            if (lower is "ctrl" or "control")
            {
                mod |= FsModifiers.Control;
            }
            else if (lower is "alt")
            {
                mod |= FsModifiers.Alt;
            }
            else if (lower is "shift")
            {
                mod |= FsModifiers.Shift;
            }
            else if (lower is "win" or "windows")
            {
                mod |= FsModifiers.Windows;
            }
            else
            {
                // Must be the primary key part
                keyPart = part;
            }
        }

        if (string.IsNullOrEmpty(keyPart))
            return false;

        uint vk = ResolveVirtualKey(keyPart);
        if (vk == 0)
            return false;

        // Add NoRepeat to prevent rapid-fire events while held down
        modifiers = (uint)(mod | FsModifiers.NoRepeat);
        virtualKey = vk;
        return true;
    }

    public static uint ResolveVirtualKey(string keyString)
    {
        string upper = keyString.Trim().ToUpperInvariant();

        return upper switch
        {
            // Navigation
            "RIGHT" or "RIGHTARROW" => 0x27, // VK_RIGHT
            "LEFT" or "LEFTARROW" => 0x25,   // VK_LEFT
            "UP" or "UPARROW" => 0x26,       // VK_UP
            "DOWN" or "DOWNARROW" => 0x28,   // VK_DOWN
            "SPACE" or "SPACEBAR" => 0x20,   // VK_SPACE
            "ENTER" or "RETURN" => 0x0D,     // VK_RETURN
            "ESC" or "ESCAPE" => 0x1B,       // VK_ESCAPE
            "TAB" => 0x09,

            // Media keys
            "PLAY" or "PLAYPAUSE" or "MEDIAPLAYPAUSE" or "MEDIA_PLAY_PAUSE" => 0xB3,
            "NEXT" or "MEDIANEXT" or "MEDIA_NEXT" => 0xB0,
            "PREV" or "PREVIOUS" or "MEDIAPREV" or "MEDIA_PREV" => 0xB1,

            // Function keys
            "F1" => 0x70,
            "F2" => 0x71,
            "F3" => 0x72,
            "F4" => 0x73,
            "F5" => 0x74,
            "F6" => 0x75,
            "F7" => 0x76,
            "F8" => 0x77,
            "F9" => 0x78,
            "F10" => 0x79,
            "F11" => 0x7A,
            "F12" => 0x7B,

            // Single letters A-Z (ASCII 0x41 - 0x5A)
            _ when upper.Length == 1 && upper[0] >= 'A' && upper[0] <= 'Z' => (uint)upper[0],

            // Numbers 0-9 (ASCII 0x30 - 0x39)
            _ when upper.Length == 1 && upper[0] >= '0' && upper[0] <= '9' => (uint)upper[0],

            _ => 0
        };
    }

    public static bool TryFormatKeyGesture(ModifierKeys modifiers, Key key, out string hotkeyString)
    {
        hotkeyString = "";

        if (key is Key.None or Key.System or
            Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or
            Key.LWin or Key.RWin)
        {
            return false;
        }

        bool isStandaloneAllowed = false;
        string? keyToken = key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => ((int)(key - Key.NumPad0)).ToString(),
            >= Key.F1 and <= Key.F12 => MarkStandalone(key.ToString(), ref isStandaloneAllowed),
            Key.Left => "Left",
            Key.Right => "Right",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Space => "Space",
            Key.Tab => "Tab",
            Key.MediaPlayPause => MarkStandalone("MediaPlayPause", ref isStandaloneAllowed),
            Key.MediaNextTrack => MarkStandalone("MediaNext", ref isStandaloneAllowed),
            Key.MediaPreviousTrack => MarkStandalone("MediaPrev", ref isStandaloneAllowed),
            _ => null
        };

        if (string.IsNullOrEmpty(keyToken))
            return false;

        if (modifiers == ModifierKeys.None && !isStandaloneAllowed)
            return false;

        var parts = new List<string>(5);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Control");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(keyToken);

        string candidate = string.Join("+", parts);
        if (!TryParse(candidate, out _, out _))
            return false;

        hotkeyString = candidate;
        return true;
    }

    private static string MarkStandalone(string token, ref bool isStandaloneAllowed)
    {
        isStandaloneAllowed = true;
        return token;
    }

    public static string FormatDisplay(string? hotkeyString)
    {
        if (string.IsNullOrWhiteSpace(hotkeyString))
            return "Not set";

        string[] parts = hotkeyString.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return "Not set";

        var formatted = parts.Select(part => part.ToLowerInvariant() switch
        {
            "control" or "ctrl" => "Ctrl",
            "alt" => "Alt",
            "shift" => "Shift",
            "windows" or "win" => "Win",
            "mediaplaypause" or "media_play_pause" => "Media Play",
            "medianext" or "media_next" => "Media Next",
            "mediaprev" or "media_prev" => "Media Prev",
            "leftarrow" => "Left",
            "rightarrow" => "Right",
            "uparrow" => "Up",
            "downarrow" => "Down",
            _ => part
        });

        return string.Join(" + ", formatted);
    }
}

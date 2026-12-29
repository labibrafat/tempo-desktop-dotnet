using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace TempoDesktop.Services;

public sealed record ThemePalette(
    string ThemeKey,
    string AccentKey,
    Color Bg,
    Color Surface1,
    Color Surface2,
    Color Surface3,
    Color Sunken,
    Color MiniPlayerBg,
    Color Hairline,
    Color HairlineStrong,
    Color CardEdgeTop,
    Color CardEdgeBottom,
    Color TextPrimary,
    Color TextSecondary,
    Color TextTertiary,
    Color Accent,
    Color OnAccent,
    Color AccentContainer,
    Color AccentBorder,
    Color AccentMuted,
    Color Positive,
    Color Negative,
    Color Warning);

public static class ThemeService
{
    public static readonly IReadOnlyList<(string Key, string Label, string BgHex, string SurfaceHex)> BaseThemes =
    [
        ("Obsidian", "Obsidian", "#000000", "#0D0D0D"),
        ("Ink", "Ink", "#0B0D12", "#12151C"),
        ("Midnight", "Midnight", "#070B16", "#0E1424"),
        ("Graphite", "Graphite", "#121212", "#1A1A1A"),
        ("Nebula", "Nebula", "#0E0A16", "#151020"),
        ("Frosted", "Frosted", "#0A0E0E", "#101414")
    ];

    public static readonly IReadOnlyList<(string Key, string Label, string Hex)> AccentChoices =
    [
        ("Silver", "Silver", "#E4E4E7"),
        ("Brass", "Brass", "#D9B97A"),
        ("Ice", "Ice", "#9DB8FF"),
        ("Lilac", "Lilac", "#B9A2FF"),
        ("Coral", "Coral", "#FF8E78"),
        ("Sage", "Sage", "#9FD0AA"),
        ("Dusty Rose", "Rose", "#D69EB3"),
        ("Teal", "Teal", "#2FDBB8")
    ];

    private static readonly Color NightTextPrimary = ParseHex("#ECE8E1");
    private static readonly Color NightTextSecondary = ParseHex("#A3A6B0");
    private static readonly Color PositiveColor = ParseHex("#8FCB9B");
    private static readonly Color NegativeColor = ParseHex("#FF7A6B");
    private static readonly Color WarningColor = ParseHex("#FFB37A");

    public static ThemePalette ResolvePalette(string? themeKey, string? accentKey)
    {
        string normalizedTheme = string.IsNullOrWhiteSpace(themeKey) ? "Obsidian" : themeKey.Trim();
        if (normalizedTheme.Equals("Dark", StringComparison.OrdinalIgnoreCase))
            normalizedTheme = "Obsidian";

        Color bg, surface1, surface2, surface3, sunken, hairline, hairlineStrong, cardEdgeTop, cardEdgeBottom;
        Color textPrimary = NightTextPrimary;
        Color textSecondary = NightTextSecondary;
        Color textTertiary;
        string resolvedThemeKey;

        switch (normalizedTheme.ToLowerInvariant())
        {
            case "ink":
                resolvedThemeKey = "Ink";
                bg = ParseHex("#0B0D12");
                surface1 = ParseHex("#12151C");
                surface2 = ParseHex("#1A1E27");
                surface3 = ParseHex("#232834");
                sunken = ParseHex("#07090C");
                hairline = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
                hairlineStrong = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
                cardEdgeTop = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
                cardEdgeBottom = Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF);
                textTertiary = ParseHex("#868A95");
                break;

            case "midnight":
                resolvedThemeKey = "Midnight";
                bg = ParseHex("#070B16");
                surface1 = ParseHex("#0E1424");
                surface2 = ParseHex("#141B2E");
                surface3 = ParseHex("#1C2540");
                sunken = ParseHex("#04070F");
                hairline = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
                hairlineStrong = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
                cardEdgeTop = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
                cardEdgeBottom = Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF);
                textTertiary = ParseHex("#868A95");
                break;

            case "graphite":
                resolvedThemeKey = "Graphite";
                bg = ParseHex("#121212");
                surface1 = ParseHex("#1A1A1A");
                surface2 = ParseHex("#222222");
                surface3 = ParseHex("#2C2C2C");
                sunken = ParseHex("#0C0C0C");
                hairline = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
                hairlineStrong = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
                cardEdgeTop = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
                cardEdgeBottom = Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF);
                textTertiary = ParseHex("#8E929C");
                break;

            case "nebula":
                resolvedThemeKey = "Nebula";
                bg = ParseHex("#0E0A16");
                surface1 = ParseHex("#151020");
                surface2 = ParseHex("#1E1730");
                surface3 = ParseHex("#281F3E");
                sunken = ParseHex("#09060F");
                hairline = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
                hairlineStrong = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
                cardEdgeTop = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
                cardEdgeBottom = Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF);
                textTertiary = ParseHex("#868A95");
                break;

            case "frosted":
                resolvedThemeKey = "Frosted";
                bg = ParseHex("#0A0E0E");
                surface1 = ParseHex("#101414");
                surface2 = ParseHex("#141818");
                surface3 = ParseHex("#181C1C");
                sunken = ParseHex("#080A0A");
                hairline = Color.FromArgb(0x0F, 0xE6, 0xEA, 0xEA);
                hairlineStrong = Color.FromArgb(0x1F, 0xE6, 0xEA, 0xEA);
                cardEdgeTop = Color.FromArgb(0x1A, 0xE6, 0xEA, 0xEA);
                cardEdgeBottom = Color.FromArgb(0x0A, 0xE6, 0xEA, 0xEA);
                textPrimary = ParseHex("#E6EAEA");
                textSecondary = ParseHex("#9AA2A2");
                textTertiary = ParseHex("#8B9494");
                break;

            default: // Obsidian
                resolvedThemeKey = "Obsidian";
                bg = ParseHex("#000000");
                surface1 = ParseHex("#0D0D0D");
                surface2 = ParseHex("#161616");
                surface3 = ParseHex("#1F1F1F");
                sunken = ParseHex("#050505");
                hairline = Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);
                hairlineStrong = Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF);
                cardEdgeTop = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
                cardEdgeBottom = Color.FromArgb(0x04, 0xFF, 0xFF, 0xFF);
                textTertiary = ParseHex("#868A95");
                break;
        }

        string normalizedAccent = string.IsNullOrWhiteSpace(accentKey) ? "Silver" : accentKey.Trim();
        if (normalizedAccent.Equals("Rose", StringComparison.OrdinalIgnoreCase))
            normalizedAccent = "Dusty Rose";

        var matchedAccent = AccentChoices.FirstOrDefault(a =>
            a.Key.Equals(normalizedAccent, StringComparison.OrdinalIgnoreCase));

        string resolvedAccentKey = matchedAccent.Key ?? "Silver";
        Color accent = ParseHex(matchedAccent.Hex ?? "#E4E4E7");
        Color onAccent = bg;
        Color accentContainer = Blend(accent, surface2, 0.14);
        Color accentBorder = Color.FromArgb(0x4D, accent.R, accent.G, accent.B);
        Color accentMuted = Blend(accent, bg, 0.65);
        Color miniPlayerBg = Color.FromArgb(0xF0, surface1.R, surface1.G, surface1.B);

        return new ThemePalette(
            ThemeKey: resolvedThemeKey,
            AccentKey: resolvedAccentKey,
            Bg: bg,
            Surface1: surface1,
            Surface2: surface2,
            Surface3: surface3,
            Sunken: sunken,
            MiniPlayerBg: miniPlayerBg,
            Hairline: hairline,
            HairlineStrong: hairlineStrong,
            CardEdgeTop: cardEdgeTop,
            CardEdgeBottom: cardEdgeBottom,
            TextPrimary: textPrimary,
            TextSecondary: textSecondary,
            TextTertiary: textTertiary,
            Accent: accent,
            OnAccent: onAccent,
            AccentContainer: accentContainer,
            AccentBorder: accentBorder,
            AccentMuted: accentMuted,
            Positive: PositiveColor,
            Negative: NegativeColor,
            Warning: WarningColor);
    }

    public static void ApplyTheme(string? themeKey, string? accentKey)
    {
        if (System.Windows.Application.Current?.Resources is not ResourceDictionary res)
            return;

        var p = ResolvePalette(themeKey, accentKey);

        SetBrush(res, "TempoBgBrush", p.Bg);
        SetBrush(res, "TempoSurface1Brush", p.Surface1);
        SetBrush(res, "TempoSurface2Brush", p.Surface2);
        SetBrush(res, "TempoSurface3Brush", p.Surface3);
        SetBrush(res, "TempoSunkenBrush", p.Sunken);
        SetBrush(res, "TempoMiniPlayerBgBrush", p.MiniPlayerBg);

        SetBrush(res, "TempoHairlineBrush", p.Hairline);
        SetBrush(res, "TempoHairlineStrongBrush", p.HairlineStrong);
        var edgeBrush = new LinearGradientBrush(p.CardEdgeTop, p.CardEdgeBottom, new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
        edgeBrush.Freeze();
        res["TempoCardEdgeBrush"] = edgeBrush;

        SetBrush(res, "TempoTextPrimaryBrush", p.TextPrimary);
        SetBrush(res, "TempoTextSecondaryBrush", p.TextSecondary);
        SetBrush(res, "TempoTextTertiaryBrush", p.TextTertiary);

        SetBrush(res, "TempoAccentBrush", p.Accent);
        SetBrush(res, "TempoOnAccentBrush", p.OnAccent);
        SetBrush(res, "TempoAccentContainerBrush", p.AccentContainer);
        SetBrush(res, "TempoAccentBorderBrush", p.AccentBorder);
        SetBrush(res, "TempoAccentMutedBrush", p.AccentMuted);

        SetBrush(res, "TempoPositiveBrush", p.Positive);
        SetBrush(res, "TempoPositiveBgBrush", Color.FromArgb(0x20, p.Positive.R, p.Positive.G, p.Positive.B));
        SetBrush(res, "TempoPositiveBorderBrush", Color.FromArgb(0x47, p.Positive.R, p.Positive.G, p.Positive.B));

        SetBrush(res, "TempoNegativeBrush", p.Negative);
        SetBrush(res, "TempoNegativeBgBrush", Color.FromArgb(0x20, p.Negative.R, p.Negative.G, p.Negative.B));
        SetBrush(res, "TempoNegativeBorderBrush", Color.FromArgb(0x47, p.Negative.R, p.Negative.G, p.Negative.B));

        SetBrush(res, "TempoWarningBrush", p.Warning);
        SetBrush(res, "TempoWarningBgBrush", Color.FromArgb(0x20, p.Warning.R, p.Warning.G, p.Warning.B));
        SetBrush(res, "TempoWarningBorderBrush", Color.FromArgb(0x47, p.Warning.R, p.Warning.G, p.Warning.B));
    }

    private static void SetBrush(ResourceDictionary res, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }

    private static Color ParseHex(string hex) =>
        (Color)ColorConverter.ConvertFromString(hex);

    private static Color Blend(Color foreground, Color background, double alpha)
    {
        byte r = (byte)Math.Clamp(Math.Round(foreground.R * alpha + background.R * (1 - alpha)), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(foreground.G * alpha + background.G * (1 - alpha)), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(foreground.B * alpha + background.B * (1 - alpha)), 0, 255);
        return Color.FromRgb(r, g, b);
    }
}

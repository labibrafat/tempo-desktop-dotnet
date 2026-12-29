using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;

namespace TempoDesktop.Helpers;

public sealed record ArtworkMiniPalette(
    Color SurfaceBg,
    Color SecondaryButtonBg,
    Color SecondaryButtonHoverBg,
    Color Accent,
    Color OnAccent,
    Color TrackBg,
    Color BorderTint);

public static class ArtworkColorExtractor
{
    public static ArtworkMiniPalette? ExtractFromBitmap(BitmapSource? bitmap)
    {
        if (bitmap == null || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            return null;

        try
        {
            double scale = 24.0 / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
            BitmapSource sampled = scale < 1.0
                ? new TransformedBitmap(bitmap, new ScaleTransform(scale, scale))
                : bitmap;

            var bgra = new FormatConvertedBitmap(sampled, PixelFormats.Bgra32, null, 0);
            int width = bgra.PixelWidth;
            int height = bgra.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[height * stride];
            bgra.CopyPixels(pixels, stride, 0);

            return ExtractFromBgra32(pixels);
        }
        catch
        {
            return null;
        }
    }

    internal static ArtworkMiniPalette? ExtractFromBgra32(byte[] pixels)
    {
        if (pixels.Length < 4)
            return null;

        double weightedR = 0, weightedG = 0, weightedB = 0, totalWeight = 0;
        double fallbackR = 0, fallbackG = 0, fallbackB = 0, fallbackCount = 0;

        for (int i = 0; i <= pixels.Length - 4; i += 4)
        {
            byte b = pixels[i];
            byte g = pixels[i + 1];
            byte r = pixels[i + 2];
            byte a = pixels[i + 3];
            if (a < 128) continue;

            RgbToHsl(r, g, b, out double _, out double s, out double l);

            fallbackR += r;
            fallbackG += g;
            fallbackB += b;
            fallbackCount++;

            // Prefer mid-tone, moderately saturated pixels (skip near-black, near-white, and flat gray)
            if (l is > 0.14 and < 0.86 && s > 0.15)
            {
                double weight = (s * s) * (1.0 - Math.Abs(l - 0.5) * 1.4);
                if (weight > 0.01)
                {
                    weightedR += r * weight;
                    weightedG += g * weight;
                    weightedB += b * weight;
                    totalWeight += weight;
                }
            }
        }

        if (fallbackCount == 0)
            return null;

        byte seedR, seedG, seedB;
        if (totalWeight > 0.25)
        {
            seedR = (byte)Math.Clamp(Math.Round(weightedR / totalWeight), 0, 255);
            seedG = (byte)Math.Clamp(Math.Round(weightedG / totalWeight), 0, 255);
            seedB = (byte)Math.Clamp(Math.Round(weightedB / totalWeight), 0, 255);
        }
        else
        {
            seedR = (byte)Math.Clamp(Math.Round(fallbackR / fallbackCount), 0, 255);
            seedG = (byte)Math.Clamp(Math.Round(fallbackG / fallbackCount), 0, 255);
            seedB = (byte)Math.Clamp(Math.Round(fallbackB / fallbackCount), 0, 255);
        }

        return BuildPaletteFromSeed(seedR, seedG, seedB);
    }

    internal static ArtworkMiniPalette BuildPaletteFromSeed(byte r, byte g, byte b)
    {
        RgbToHsl(r, g, b, out double h, out double s, out _);

        bool isMonochrome = s < 0.08;
        double surfaceSat = isMonochrome ? 0.0 : Math.Clamp(s * 0.55, 0.16, 0.36);
        double buttonSat = isMonochrome ? 0.0 : Math.Clamp(s * 0.60, 0.18, 0.40);
        double accentSat = isMonochrome ? 0.0 : Math.Clamp(s * 0.95, 0.42, 0.72);

        Color surfaceBase = HslToRgb(h, surfaceSat, 0.115);
        Color surfaceBg = Color.FromArgb(0xF5, surfaceBase.R, surfaceBase.G, surfaceBase.B);
        Color secondaryBg = HslToRgb(h, buttonSat, 0.22);
        Color secondaryHoverBg = HslToRgb(h, buttonSat, 0.29);
        Color accent = isMonochrome
            ? Color.FromRgb(0xE4, 0xE4, 0xE7)
            : HslToRgb(h, accentSat, 0.70);
        Color onAccent = HslToRgb(h, surfaceSat, 0.09);
        Color trackBg = HslToRgb(h, buttonSat, 0.26);
        Color borderTint = Color.FromArgb(0x2E, accent.R, accent.G, accent.B);

        return new ArtworkMiniPalette(
            SurfaceBg: surfaceBg,
            SecondaryButtonBg: secondaryBg,
            SecondaryButtonHoverBg: secondaryHoverBg,
            Accent: accent,
            OnAccent: onAccent,
            TrackBg: trackBg,
            BorderTint: borderTint);
    }

    internal static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;

        l = (max + min) / 2.0;

        if (delta < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);

        if (Math.Abs(max - r) < 1e-6)
            h = ((g - b) / delta + (g < b ? 6.0 : 0.0)) / 6.0;
        else if (Math.Abs(max - g) < 1e-6)
            h = ((b - r) / delta + 2.0) / 6.0;
        else
            h = ((r - g) / delta + 4.0) / 6.0;
    }

    internal static Color HslToRgb(double h, double s, double l)
    {
        double r, g, b;
        if (s < 1e-6)
        {
            r = g = b = l;
        }
        else
        {
            double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
            double p = 2.0 * l - q;
            r = HueToRgb(p, q, h + 1.0 / 3.0);
            g = HueToRgb(p, q, h);
            b = HueToRgb(p, q, h - 1.0 / 3.0);
        }

        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0) t += 1;
        if (t > 1) t -= 1;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 0.5) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }
}

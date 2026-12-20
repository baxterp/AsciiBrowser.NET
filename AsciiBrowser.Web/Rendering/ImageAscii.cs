namespace AsciiBrowser.Web.Rendering;

public readonly record struct ArtCell(string Ch, string? Hex);

/// <summary>Converts pixels to ASCII art the way the Python "ASCII Magic" library does: each cell takes the brightness of one
/// (already downscaled) pixel, indexes into a density ramp, and keeps that pixel's colour. ASCII Magic is Python-only, so this is a
/// C# reimplementation of the same idea, plus brightness, contrast and invert.</summary>
public static class ImageAscii
{
    /// <summary>ASCII Magic's own density ramp (dark to bright).</summary>
    private const string Dense =
        " .`-_':,;^=+/\"|)\\<>)iv%xclrs{*}I?!][1taeo7zjLunT#JCwfy325Fp6mqSghVd4EgXPGZbYkOA&8U$@KHDBWNMR0QQ";

    private static readonly Dictionary<string, string> Palettes = new()
    {
        ["magic"] = Dense,
        ["classic"] = " .:-=+*#%@",
        ["detailed"] = " .'`^\",:;Il!i><~+_-?][}{1)(|/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$",
        ["blocks"] = " \u2591\u2592\u2593\u2588",
    };

    public static string ResolveRamp(string name, string charset)
    {
        var ramp = Palettes.TryGetValue(name, out var r) ? r : Palettes["classic"];
        if (charset == "ascii")
        {
            foreach (var ch in ramp)
            {
                if (ch > 127) return Palettes["classic"];
            }
        }
        return ramp;
    }

    /// <summary>rgba: cols*rows pixels, 4 bytes each, row-major.</summary>
    public static ArtCell[][] Convert(byte[] rgba, int cols, int rows, string ramp, bool colour,
                                      double brightness, double contrast, bool invert)
    {
        var chars = string.IsNullOrEmpty(ramp) ? Palettes["classic"] : ramp;
        if (invert)
        {
            var arr = chars.ToCharArray();
            Array.Reverse(arr);
            chars = new string(arr);
        }

        var result = new ArtCell[rows][];
        for (int y = 0; y < rows; y++)
        {
            result[y] = new ArtCell[cols];
            for (int x = 0; x < cols; x++)
            {
                int i = (y * cols + x) * 4;
                if (i + 2 >= rgba.Length)
                {
                    result[y][x] = new ArtCell(" ", null);
                    continue;
                }

                double r = rgba[i], g = rgba[i + 1], b = rgba[i + 2];
                if (brightness != 1.0) { r *= brightness; g *= brightness; b *= brightness; }
                if (contrast != 1.0)
                {
                    r = (r - 128) * contrast + 128;
                    g = (g - 128) * contrast + 128;
                    b = (b - 128) * contrast + 128;
                }
                r = Math.Clamp(r, 0, 255);
                g = Math.Clamp(g, 0, 255);
                b = Math.Clamp(b, 0, 255);

                double lum = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                int idx = Math.Clamp((int)(lum * (chars.Length - 1)), 0, chars.Length - 1);
                string? hex = colour ? "#" + ((int)r).ToString("x2") + ((int)g).ToString("x2") + ((int)b).ToString("x2") : null;
                result[y][x] = new ArtCell(chars[idx].ToString(), hex);
            }
        }
        return result;
    }
}

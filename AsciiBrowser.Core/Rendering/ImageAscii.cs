using AsciiBrowser.Core.Models;

namespace AsciiBrowser.Core.Rendering;

/// <summary>One cell of converted image. <paramref name="BgHex"/> is only set by the half-block (HD) palette.</summary>
public readonly record struct ArtCell(string Ch, string? Hex, string? BgHex = null);

/// <summary>A converted image. When <paramref name="K"/> is above 1, <paramref name="Cells"/> has K x K characters for each
/// cell the image covers, to be drawn in a font K times smaller.</summary>
public sealed record ArtImage(ArtCell[][] Cells, int K);

/// <summary>Converts pixels to character art. The text palettes pick a character from a density ramp by brightness (the idea of
/// the Python "ASCII Magic" library), or a line character where the cell holds a clear edge. The HD palette shows two pixels per
/// cell with half-block characters.</summary>
public static class ImageAscii
{
    /// <summary>ASCII Magic's own density ramp (dark to bright).</summary>
    private const string Dense =
        " .`-_':,;^=+/\"|)\\<>)iv%xclrs{*}I?!][1taeo7zjLunT#JCwfy325Fp6mqSghVd4EgXPGZbYkOA&8U$@KHDBWNMR0QQ";

    private const string Classic = " .:-=+*#%@";
    private const string Upper = "\u2580", Lower = "\u2584", Full = "\u2588";

    private static readonly Dictionary<string, string> Palettes = new()
    {
        ["magic"] = Dense,
        ["classic"] = Classic,
        ["detailed"] = " .'`^\",:;Il!i><~+_-?][}{1)(|/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$",
        ["blocks"] = " \u2591\u2592\u2593\u2588",
    };

    // Ordered dither thresholds, used where HD has only the theme colour to work with.
    private static readonly double[,] Bayer =
    {
        { 0.5 / 16, 8.5 / 16, 2.5 / 16, 10.5 / 16 }, { 12.5 / 16, 4.5 / 16, 14.5 / 16, 6.5 / 16 },
        { 3.5 / 16, 11.5 / 16, 1.5 / 16, 9.5 / 16 }, { 15.5 / 16, 7.5 / 16, 13.5 / 16, 5.5 / 16 },
    };

    private readonly record struct Rgb(double R, double G, double B)
    {
        public double Lum => (0.299 * R + 0.587 * G + 0.114 * B) / 255.0;

        // Rounded to steps of 4: invisible, and neighbouring cells merge into far fewer runs.
        public string Hex => "#" + Step(R) + Step(G) + Step(B);
        private static string Step(double v) => Math.Min(255, ((int)v + 2) / 4 * 4).ToString("x2");
    }

    private static bool HalfBlocks(RenderSettings cfg) => cfg.Palette == "hd" && cfg.Charset != "ascii";

    /// <summary>How many pixels across and down <see cref="Convert"/> needs for each character cell.</summary>
    public static (int X, int Y) SamplesPerCell(RenderSettings cfg, int k = 1) => HalfBlocks(cfg) ? (1, 2) : k > 1 ? (2, 4) : (3, 6);

    /// <summary>True if a "#rrggbb" background is light, so that ink on it has to be dark.</summary>
    public static bool IsLight(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var n)
        && new Rgb(n >> 16, (n >> 8) & 255, n & 255).Lum > 0.5;

    /// <summary>rgba: the image at <see cref="SamplesPerCell"/> resolution, 4 bytes a pixel, row-major.</summary>
    public static ArtCell[][] Convert(byte[] rgba, int cols, int rows, RenderSettings cfg, bool lightBackground, int k = 1)
    {
        var (sx, sy) = SamplesPerCell(cfg, k);
        int width = cols * sx, height = rows * sy;
        bool colour = cfg.Color == "rgb", hd = HalfBlocks(cfg);
        // The ramp runs from no ink to most ink. On a light background ink is dark, so it follows darkness instead.
        bool darkInk = colour && lightBackground;

        var pixels = new Rgb[width * height];
        for (int p = 0; p < pixels.Length; p++)
        {
            int i = p * 4;
            pixels[p] = i + 2 < rgba.Length ? new Rgb(rgba[i], rgba[i + 1], rgba[i + 2]) : new Rgb(255, 255, 255);
        }

        var (low, high) = Levels(pixels);
        for (int p = 0; p < pixels.Length; p++)
        {
            var c = pixels[p];
            pixels[p] = new Rgb(Adjust(c.R, cfg), Adjust(c.G, cfg), Adjust(c.B, cfg));
        }
        // Auto contrast decides which characters are used; the colours stay as they are on the page.
        double Tone(Rgb c) => Math.Clamp((c.Lum - low) / (high - low), 0, 1);
        double Ink(Rgb c) => darkInk != cfg.Invert ? 1 - Tone(c) : Tone(c);

        var ramp = Palettes.TryGetValue(cfg.Palette, out var r) ? r : Classic;
        if (cfg.Charset == "ascii" && ramp.Any(ch => ch > 127)) ramp = Classic;
        bool edges = cfg.Palette != "blocks";

        var result = new ArtCell[rows][];
        var cell = new Rgb[sx * sy];
        for (int y = 0; y < rows; y++)
        {
            result[y] = new ArtCell[cols];
            for (int x = 0; x < cols; x++)
            {
                for (int j = 0; j < sy; j++)
                    for (int i = 0; i < sx; i++) cell[j * sx + i] = pixels[(y * sy + j) * width + x * sx + i];

                if (hd)
                {
                    Rgb top = cell[0], bottom = cell[1];
                    if (colour)
                    {
                        if (cfg.Invert) (top, bottom) = (Negative(top), Negative(bottom));
                        result[y][x] = new ArtCell(Upper, top.Hex, bottom.Hex);
                    }
                    else
                    {
                        bool t = Ink(top) > Bayer[(y * 2) % 4, x % 4], b = Ink(bottom) > Bayer[(y * 2 + 1) % 4, x % 4];
                        result[y][x] = new ArtCell(t ? (b ? Full : Upper) : (b ? Lower : " "), null);
                    }
                    continue;
                }

                var mean = Average(cell);
                if (edges && Edge(cell, sx, sy, Tone) is { } line)
                {
                    // Coloured like the inked side of the edge, so outlines stay visible against the background.
                    double mid = cell.Average(Ink);
                    var inked = Average(cell.Where(c => Ink(c) >= mid).ToArray());
                    result[y][x] = new ArtCell(line, colour ? inked.Hex : null);
                    continue;
                }

                int idx = Math.Clamp((int)(Ink(mean) * (ramp.Length - 1) + 0.5), 0, ramp.Length - 1);
                result[y][x] = new ArtCell(ramp[idx].ToString(), colour ? mean.Hex : null);
            }
        }
        return result;
    }

    private static double Adjust(double v, RenderSettings cfg) =>
        Math.Clamp((v * cfg.Brightness - 128) * cfg.Contrast + 128, 0, 255);

    private static Rgb Negative(Rgb c) => new(255 - c.R, 255 - c.G, 255 - c.B);

    private static Rgb Average(Rgb[] p) => new(p.Average(c => c.R), p.Average(c => c.G), p.Average(c => c.B));

    /// <summary>Auto contrast: the brightness range holding all but the darkest and lightest 2% of the image. A nearly flat
    /// image is left alone, so that noise in it is not blown up into a pattern.</summary>
    private static (double Low, double High) Levels(Rgb[] pixels)
    {
        var histogram = new int[256];
        foreach (var p in pixels) histogram[Math.Clamp((int)(p.Lum * 255), 0, 255)]++;

        int skip = pixels.Length / 50, low = 0, high = 255;
        for (int seen = 0; low < 255 && (seen += histogram[low]) <= skip; low++) { }
        for (int seen = 0; high > 0 && (seen += histogram[high]) <= skip; high--) { }
        return high - low < 40 ? (0, 1) : (low / 255.0, high / 255.0);
    }

    /// <summary>A line character if the cell is crossed by a strong edge with one clear direction, otherwise null.</summary>
    private static string? Edge(Rgb[] cell, int w, int h, Func<Rgb, double> tone)
    {
        double min = 1, max = 0, xx = 0, yy = 0, xy = 0, weight = 0, weightedY = 0;
        var t = new double[cell.Length];
        for (int i = 0; i < cell.Length; i++)
        {
            t[i] = tone(cell[i]);
            min = Math.Min(min, t[i]);
            max = Math.Max(max, t[i]);
        }
        if (max - min < 0.35) return null;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - 1), x1 = Math.Min(w - 1, x + 1), y0 = Math.Max(0, y - 1), y1 = Math.Min(h - 1, y + 1);
                double gx = t[y * w + x1] - t[y * w + x0], gy = t[y1 * w + x] - t[y0 * w + x];
                double g = gx * gx + gy * gy;
                xx += gx * gx; yy += gy * gy; xy += gx * gy;
                weight += g; weightedY += g * y;
            }
        }
        // Coherence: 1 when every change runs the same way, near 0 for texture and corners.
        if (xx + yy <= 0 || Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy) / (xx + yy) < 0.6) return null;

        // Direction of the change in degrees (y grows downwards); the line runs at right angles to it.
        double angle = 0.5 * Math.Atan2(2 * xy, xx - yy) * 180 / Math.PI;
        if (Math.Abs(angle) <= 22.5) return "|";
        if (Math.Abs(angle) >= 67.5) return weightedY / weight > (h - 1) * 0.62 ? "_" : "-";
        return angle > 0 ? "/" : "\\";
    }
}

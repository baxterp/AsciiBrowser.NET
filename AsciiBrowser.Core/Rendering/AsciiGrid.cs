using System.Security.Cryptography;
using System.Text;
using AsciiBrowser.Core.Models;

namespace AsciiBrowser.Core.Rendering;

/// <summary>One character cell = 7 x 14 CSS pixels (a 1:2 terminal aspect). Chromium's viewport is set to cols*7 by rows*14,
/// so converting a pixel coordinate to a cell is a plain division.</summary>
public static class CellMetrics
{
    public const int W = 7;
    public const int H = 14;
}

public sealed class Cell
{
    public string Ch = " ";
    public string? Fg;
    public string? Bg;
    public int Fl;          // 1 bold, 2 underline, 4 inverse, 8 italic, 16 struck through
    public string? R;       // region id
    public int K;           // 0 empty, 1 art/border, 2 text
    public bool Pixels;     // Bg is half of an HD image pixel pair
    public double Scale;    // above 1: Ch is a whole piece of large text, drawn this many times bigger
    public int Span;        // and covering this many cells, the rest of which are empty
}

/// <summary>A clickable area: where to click in Chromium (pixels) plus extra data for dropdowns.</summary>
public sealed class Region
{
    public string Kind = "";
    public double X;
    public double Y;
    public string? Href;
    public List<string>? Opts;
    public int Sel;
}

/// <summary>A picture laid over the grid: its first cell, its size in cells, characters per cell (K) and the K*Rows lines of runs.</summary>
public sealed record GridOverlay(int R, int C, int Rows, int Cols, int K, List<List<object?[]>> Lines);

/// <summary>The virtual terminal framebuffer.</summary>
public sealed class AsciiGrid
{
    // Border cells remember which directions have a line, so junctions pick the right box-drawing glyph.
    private const int U = 1, D = 2, L = 4, Rt = 8;

    private static readonly Dictionary<int, string> UnicodeBox = new()
    {
        [1] = "\u2502", [2] = "\u2502", [3] = "\u2502",
        [4] = "\u2500", [8] = "\u2500", [12] = "\u2500",
        [10] = "\u250c", [6] = "\u2510", [9] = "\u2514", [5] = "\u2518",
        [11] = "\u251c", [7] = "\u2524", [14] = "\u252c", [13] = "\u2534", [15] = "\u253c",
    };

    private readonly int[,] _dirs;

    public int Cols { get; }
    public int Rows { get; }
    public bool Rgb { get; }
    public bool AsciiOnly { get; }
    public Cell[][] Cells { get; }
    public Dictionary<string, Region> Regions { get; } = new();

    /// <summary>Pictures drawn in a smaller font over the grid, in painting order.</summary>
    public List<GridOverlay> Overlays { get; } = new();

    public string RuleChar => AsciiOnly ? "-" : "\u2500";

    public AsciiGrid(int cols, int rows, bool asciiOnly, bool rgb)
    {
        Cols = cols;
        Rows = rows;
        AsciiOnly = asciiOnly;
        Rgb = rgb;
        _dirs = new int[rows, cols];
        Cells = new Cell[rows][];
        for (int r = 0; r < rows; r++)
        {
            Cells[r] = new Cell[cols];
            for (int c = 0; c < cols; c++) Cells[r][c] = new Cell();
        }
    }

    /// <summary>Colours are only used in full RGB mode; otherwise the terminal theme colour applies.</summary>
    public string? Fg(string? colour) => Rgb ? colour : null;

    public string MakeRegion(string kind, double px, double py, string? href = null, List<string>? opts = null, int sel = 0)
    {
        var raw = kind + "|" + (int)px + "|" + (int)py + "|" + href;
        var id = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(raw))).Substring(0, 8).ToLowerInvariant();
        Regions[id] = new Region { Kind = kind, X = px, Y = py, Href = href, Opts = opts, Sel = sel };
        return id;
    }

    private int? FreeCol(int row, int c, int w, bool gap)
    {
        var cells = Cells[row];
        while (c < Cols)
        {
            int from = Math.Max(0, c - (gap ? 1 : 0));
            int to = Math.Min(Cols, c + w);
            int last = -1;
            for (int i = from; i < to; i++)
            {
                if (cells[i].K == 2) last = i;
            }
            if (last < 0) return c;
            c = last + 2;
        }
        return null;
    }

    /// <summary>Writes text. When push is true and the spot is taken by other text, the text moves right (or to the next row)
    /// instead of overwriting; gap keeps one blank cell between neighbours that had a space between them on the page.</summary>
    public void Put(int row, int col, string s, string? fg = null, int fl = 0, string? rid = null, bool push = true, bool gap = false, double scale = 1)
    {
        var glyphs = Glyphs.Clean(s, AsciiOnly);
        if (glyphs.Count == 0 || col >= Cols) return;
        col = Math.Max(0, col);

        int w = 0;
        foreach (var g in glyphs) w += g.W;
        int span = scale > 1 ? (int)Math.Ceiling(w * scale - 0.01) : w;
        if (span > Cols - col) { scale = 1; span = w; }       // no room to draw it large
        w = span;

        int targetRow = -1, targetCol = -1;
        for (int rr = row; rr <= row + 1; rr++)
        {
            if (rr < 0 || rr >= Rows) continue;
            int? c = push ? FreeCol(rr, col, w, gap) : col;
            if (c.HasValue && (c.Value + w <= Cols || c.Value == col))
            {
                targetRow = rr;
                targetCol = c.Value;
                break;
            }
        }
        if (targetRow < 0)
        {
            if (row < 0 || row >= Rows) return;
            targetRow = row;
            targetCol = col;
        }

        int x = targetCol;
        if (scale > 1)
        {
            for (int i = 0; i < span && x + i < Cols; i++)
            {
                var part = Cells[targetRow][x + i];
                part.Ch = i == 0 ? string.Concat(glyphs.Select(g => g.Ch)) : "";
                part.Scale = i == 0 ? scale : 0; part.Span = i == 0 ? span : 0;
                part.Fg = fg; part.Fl = fl; part.R = rid; part.K = 2; part.Pixels = false;
            }
            return;
        }
        foreach (var g in glyphs)
        {
            if (x + g.W > Cols) break;
            var cell = Cells[targetRow][x];
            // Text over HD image pixels keeps them behind it only if it can still be read (dark on light or light on dark).
            // Otherwise it gets a plain backing that contrasts with it; the page's own colour might not.
            if (cell.Pixels && ImageAscii.IsLight(fg) == ImageAscii.IsLight(cell.Bg)) cell.Bg = ImageAscii.IsLight(fg) ? "#181818" : "#f0f0f0";
            cell.Pixels = false;
            cell.Ch = g.Ch; cell.Fg = fg; cell.Fl = fl; cell.R = rid; cell.K = 2;
            if (g.W == 2 && x + 1 < Cols)
            {
                var next = Cells[targetRow][x + 1];
                next.Ch = ""; next.Fg = fg; next.Fl = fl; next.R = rid; next.K = 2;
            }
            x += g.W;
        }
    }

    public void FillBg(int r0, int c0, int r1, int c1, string? colour)
    {
        for (int r = Math.Max(0, r0); r <= Math.Min(Rows - 1, r1); r++)
        {
            for (int c = Math.Max(0, c0); c <= Math.Min(Cols - 1, c1); c++)
            {
                var cell = Cells[r][c];
                cell.Bg = colour; cell.Pixels = false; cell.Ch = " "; cell.K = 0; cell.Fl = 0; cell.R = null; cell.Fg = null;
                _dirs[r, c] = 0;
            }
        }
    }

    /// <summary>Plain single character (used for horizontal rules).</summary>
    public void SetLine(int r, int c, string ch, string? fg)
    {
        if (r < 0 || r >= Rows || c < 0 || c >= Cols) return;
        var cell = Cells[r][c];
        if (cell.K == 2) return;
        cell.Ch = ch; cell.K = 1; cell.Fg = fg;
    }

    private void AddDir(int r, int c, int mask, string? fg)
    {
        if (r < 0 || r >= Rows || c < 0 || c >= Cols) return;
        var cell = Cells[r][c];
        if (cell.K == 2) return;     // text always wins over borders
        int m = _dirs[r, c] | mask;
        _dirs[r, c] = m;
        if (AsciiOnly)
        {
            cell.Ch = ((m & 3) != 0 && (m & 12) != 0) ? "+" : ((m & 3) != 0 ? "|" : "-");
        }
        else
        {
            cell.Ch = UnicodeBox.TryGetValue(m, out var glyph) ? glyph : "+";
        }
        cell.K = 1;
        cell.Fg = fg;
    }

    public void DrawBox(int r0, int c0, int r1, int c1, Sides sides, string? fg = null)
    {
        if (r1 <= r0)     // too short for a frame: a single horizontal rule
        {
            if (sides.T || sides.B)
            {
                for (int c = c0; c <= c1; c++)
                {
                    int m = (c > c0 ? L : 0) | (c < c1 ? Rt : 0);
                    if (m == 0) m = Rt;
                    AddDir(r0, c, m, fg);
                }
            }
            return;
        }

        if (sides.T)
        {
            for (int c = c0; c <= c1; c++) AddDir(r0, c, (c > c0 ? L : 0) | (c < c1 ? Rt : 0), fg);
        }
        if (sides.B)
        {
            for (int c = c0; c <= c1; c++) AddDir(r1, c, (c > c0 ? L : 0) | (c < c1 ? Rt : 0), fg);
        }
        if (sides.L)
        {
            for (int r = r0; r <= r1; r++) AddDir(r, c0, (r > r0 ? U : 0) | (r < r1 ? D : 0), fg);
        }
        if (sides.R)
        {
            for (int r = r0; r <= r1; r++) AddDir(r, c1, (r > r0 ? U : 0) | (r < r1 ? D : 0), fg);
        }
    }
}

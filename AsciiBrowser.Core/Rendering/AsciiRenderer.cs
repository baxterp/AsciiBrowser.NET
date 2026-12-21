using System.Text;
using AsciiBrowser.Core.Models;

namespace AsciiBrowser.Core.Rendering;

/// <summary>Turns the items extracted from Chromium into a character grid. All layout (wrapping, widths, positions) was already
/// done by Chromium; this only maps pixel rectangles to cells and draws them.</summary>
public static class AsciiRenderer
{
    private static int Floor(double v, int d) => (int)Math.Floor(v / d);

    private static string Trunc(string s, int n) => n <= 0 ? "" : (s.Length <= n ? s : s.Substring(0, n));

    /// <summary>Cells covered by an item: (first row, first column, extra rows, extra columns).</summary>
    public static (int R0, int C0, int Dr, int Dc) CellSpan(ExtractItem it)
    {
        int c0 = Floor(it.X, CellMetrics.W);
        int c1 = Floor(it.X + it.W - 1, CellMetrics.W);
        int r0 = Floor(it.Y, CellMetrics.H);
        int r1 = Floor(it.Y + it.H - 1, CellMetrics.H);
        return (r0, c0, Math.Max(0, r1 - r0), Math.Max(0, c1 - c0));
    }

    public static AsciiGrid Compose(ExtractResult data, RenderSettings cfg, IReadOnlyDictionary<ExtractItem, ArtImage> art)
    {
        int cols = cfg.Cols, rows = cfg.Rows;
        bool rgb = cfg.Color == "rgb";
        var g = new AsciiGrid(cols, rows, cfg.Charset == "ascii", rgb);
        var pictures = new List<(int R, int C, int Rows, int Cols, ArtImage Art)>();

        foreach (var it in data.Items)
        {
            switch (it.T)
            {
                case "bg":
                {
                    if (rgb)
                    {
                        var (r0, c0, dr, dc) = CellSpan(it);
                        g.FillBg(r0, c0, r0 + dr, c0 + dc, it.C);
                    }
                    break;
                }
                case "box":
                {
                    int c0, c1, r0, r1;
                    if (it.Tbl)
                    {
                        // Table grid lines are shared by neighbouring cells; use the same floor() mapping text uses so text sits between them.
                        c0 = Floor(it.X, CellMetrics.W);
                        c1 = Floor(it.X + it.W, CellMetrics.W);
                        r0 = Floor(it.Y, CellMetrics.H);
                        r1 = Floor(it.Y + it.H, CellMetrics.H);
                    }
                    else
                    {
                        c0 = Floor(it.X, CellMetrics.W);
                        c1 = Floor(it.X + it.W - 1, CellMetrics.W);
                        r0 = Floor(it.Y, CellMetrics.H);
                        r1 = Floor(it.Y + it.H - 1, CellMetrics.H);
                    }
                    g.DrawBox(r0, c0, r1, Math.Min(c1, cols - 1), it.Sd ?? Sides.All(), g.Fg(it.C));
                    break;
                }
                case "hr":
                {
                    int row = Floor(it.Y, CellMetrics.H);
                    int c0 = Floor(it.X, CellMetrics.W);
                    int end = Math.Min(cols, c0 + Floor(it.W, CellMetrics.W));
                    for (int c = c0; c < end; c++) g.SetLine(row, c, g.RuleChar, null);
                    break;
                }
                case "text":
                {
                    int row = Floor(it.Y + it.H / 2, CellMetrics.H);
                    int col = it.Col ?? (int)Math.Round(it.X / CellMetrics.W);
                    string s = it.S ?? "";
                    int fl = 0;
                    // Weight, slant and lines are whatever the page's CSS says; nothing is added for links or headings.
                    if (it.B) fl |= 1;
                    if (it.U) fl |= 2;
                    if (it.I) fl |= 8;
                    if (it.St) fl |= 16;
                    string? rid = null;
                    if (it.Rg != null)
                    {
                        rid = g.MakeRegion(it.Rg.K, it.X + it.W / 2, it.Y + it.H / 2, it.Rg.Href);
                    }
                    if (row < 0 || row >= rows) break;
                    g.Put(row, col, s, g.Fg(it.C), fl, rid, gap: it.Sp, scale: it.Sc);
                    break;
                }
                case "vis":
                {
                    var (r0, c0, dr, dc) = CellSpan(it);
                    int nr = dr + 1;
                    int nc = Math.Min(dc + 1, cols - c0);
                    if (nr <= 0 || nc <= 0) break;

                    if (art.TryGetValue(it, out var image) && image.K > 1)
                    {
                        // Drawn later as an overlay in a smaller font. The cells beneath are left blank, except where text lands.
                        pictures.Add((r0, c0, nr, nc, image));
                        for (int rr = 0; rr < nr; rr++)
                        {
                            for (int cc = 0; cc < nc; cc++)
                            {
                                int gr = r0 + rr, gc = c0 + cc;
                                if (gr < 0 || gr >= rows || gc < 0 || gc >= cols) continue;
                                var cell = g.Cells[gr][gc];
                                if (cell.K == 2) continue;
                                cell.Ch = " "; cell.Fg = null; cell.Pixels = false; cell.K = 1;
                            }
                        }
                    }
                    else if (art.TryGetValue(it, out image))
                    {
                        var cells = image.Cells;
                        for (int rr = 0; rr < nr && rr < cells.Length; rr++)
                        {
                            for (int cc = 0; cc < nc && cc < cells[rr].Length; cc++)
                            {
                                int gr = r0 + rr, gc = c0 + cc;
                                if (gr < 0 || gr >= rows || gc < 0 || gc >= cols) continue;
                                var cell = g.Cells[gr][gc];
                                if (cell.K == 2) continue;
                                cell.Ch = cells[rr][cc].Ch;
                                cell.Fg = g.Fg(cells[rr][cc].Hex);
                                if (cells[rr][cc].BgHex is { } under && g.Rgb)
                                {
                                    cell.Bg = under;
                                    cell.Pixels = true;
                                }
                                cell.K = 1;
                            }
                        }
                    }
                    else
                    {
                        // No art (semantic mode, image not loaded, or too large): draw a labelled frame instead.
                        g.DrawBox(r0, c0, r0 + Math.Max(dr, 2), c0 + Math.Max(dc, 5), Sides.All());
                        string label = (it.Tag == "img" || it.Tag == "bg") ? "IMG" : (it.Tag ?? "IMG").ToUpperInvariant();
                        string alt = (it.Alt ?? "").Trim();
                        string text = dc > 6 ? Trunc("[" + label + "] " + alt, Math.Max(0, dc - 2)) : "[" + label + "]";
                        g.Put(r0 + 1, c0 + 2, text, null, 0, null, push: false);
                    }
                    break;
                }
                case "ctl":
                    DrawControl(g, it);
                    break;
            }
        }
        foreach (var p in pictures) AddOverlay(g, p.R, p.C, p.Rows, p.Cols, p.Art);
        return g;
    }

    /// <summary>Turns a picture into an overlay. Cells that something else was drawn on top of (text, borders, later backgrounds)
    /// become holes, so the overlay never hides them; text over a picture gets a plain backing it can be read against.</summary>
    private static void AddOverlay(AsciiGrid g, int r0, int c0, int nr, int nc, ArtImage art)
    {
        int k = art.K;
        int rowFrom = Math.Max(0, -r0), rowTo = Math.Min(nr, g.Rows - r0);
        int colFrom = Math.Max(0, -c0), colTo = Math.Min(nc, g.Cols - c0);
        if (rowTo <= rowFrom || colTo <= colFrom) return;

        var lines = new List<List<object?[]>>();
        for (int rr = rowFrom; rr < rowTo; rr++)
        {
            for (int sub = 0; sub < k; sub++)
            {
                var runs = new List<object?[]>();
                var sb = new StringBuilder();
                string? fg = null, bg = null;
                void Flush()
                {
                    if (sb.Length > 0) runs.Add(new object?[] { sb.ToString(), fg, bg, 0, null });
                    sb.Clear();
                }
                var source = art.Cells[rr * k + sub];
                for (int cc = colFrom; cc < colTo; cc++)
                {
                    var cell = g.Cells[r0 + rr][c0 + cc];
                    bool shown = cell.K == 1 && cell.Ch == " ";
                    if (!shown && cell.K == 2 && g.Rgb && cell.Bg == null && cell.Fg != null)
                        cell.Bg = ImageAscii.IsLight(cell.Fg) ? "#181818" : "#f0f0f0";
                    for (int s = 0; s < k; s++)
                    {
                        string ch = " ";
                        string? f = null, b = null;
                        if (shown && cc * k + s < source.Length)
                        {
                            var a = source[cc * k + s];
                            ch = a.Ch; f = g.Fg(a.Hex); b = g.Rgb ? a.BgHex : null;
                        }
                        if (sb.Length > 0 && (f != fg || b != bg)) Flush();
                        if (sb.Length == 0) { fg = f; bg = b; }
                        sb.Append(ch);
                    }
                }
                Flush();
                lines.Add(runs);
            }
        }
        g.Overlays.Add(new GridOverlay(r0 + rowFrom, c0 + colFrom, rowTo - rowFrom, colTo - colFrom, k, lines));
    }

    private static string Center(string s, int width)
    {
        if (s.Length >= width) return s;
        int left = (width - s.Length) / 2;
        return (new string(' ', left) + s).PadRight(width);
    }

    private static void DrawControl(AsciiGrid g, ExtractItem it)
    {
        string k = it.K ?? "";
        int row = Floor(it.Y + it.H / 2, CellMetrics.H);
        int col = (int)Math.Round(it.X / CellMetrics.W);
        int n = Math.Max(1, (int)Math.Round(it.W / CellMetrics.W));
        int fl = 1 | (it.Foc ? 4 : 0);
        string? fg = g.Fg(it.C);
        bool sp = it.Sp;
        double cx = it.X + it.W / 2, cy = it.Y + it.H / 2;

        switch (k)
        {
            case "checkbox":
            case "radio":
            {
                string s = k == "checkbox" ? (it.Checked ? "[x]" : "[ ]") : (it.Checked ? "(*)" : "( )");
                g.Put(row, col, s, fg, fl, g.MakeRegion(k, cx, cy), gap: sp);
                break;
            }
            case "button":
            {
                string label = string.Join(" ", (it.Label ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                n = Math.Max(label.Length + 4, Math.Min(n, 60));
                g.Put(row, col, "[" + Center(label, n - 2) + "]", fg, fl, g.MakeRegion("button", cx, cy), gap: sp);
                break;
            }
            case "text":
            case "password":
            {
                n = Math.Min(Math.Max(n, 8), 60);
                string val = it.Value ?? "";
                string shown = k == "password" ? new string('*', val.Length) : val;
                string body;
                if (shown.Length == 0)
                {
                    string ph = it.Ph ?? "";
                    body = ph.Length > 0 ? Trunc(ph, n - 2).PadRight(n - 2, '_') : new string('_', n - 2);
                }
                else
                {
                    string tail = shown.Length > n - 2 ? shown.Substring(shown.Length - (n - 2)) : shown;
                    body = tail.PadRight(n - 2, '_');
                }
                g.Put(row, col, "[" + body + "]", fg, fl, g.MakeRegion("text", cx, cy), gap: sp);
                break;
            }
            case "textarea":
            {
                var (r0, c0, dr, dc) = CellSpan(it);
                string rid = g.MakeRegion("text", cx, cy);
                int c1 = Math.Min(c0 + Math.Max(dc, 6), g.Cols - 1);
                g.DrawBox(r0, c0, r0 + Math.Max(dr, 2), c1, Sides.All(), fg);
                int inner = Math.Max(1, Math.Min(dc, g.Cols - c0) - 1);
                string text = !string.IsNullOrEmpty(it.Value) ? it.Value! : (it.Ph ?? "");
                var lines = new List<string>();
                foreach (var para0 in text.Split('\n'))
                {
                    string para = para0.TrimEnd('\r');
                    while (para.Length > inner)
                    {
                        lines.Add(para.Substring(0, inner));
                        para = para.Substring(inner);
                    }
                    lines.Add(para);
                }
                int max = Math.Max(dr, 2) - 1;
                for (int i = 0; i < lines.Count && i < max; i++)
                {
                    g.Put(r0 + 1 + i, c0 + 1, lines[i], fg, it.Foc ? 4 : 0, rid, push: false);
                }
                break;
            }
            case "select":
            {
                string label = it.Label ?? "";
                n = Math.Max(label.Length + 6, Math.Min(n, 50));
                string inner = Trunc(label, n - 6).PadRight(n - 6);
                string rid = g.MakeRegion("select", cx, cy, null, it.Opts, it.Sel);
                g.Put(row, col, "[ " + inner + " v ]", fg, fl, rid, gap: sp);
                break;
            }
            case "progress":
            case "range":
            {
                n = Math.Min(Math.Max(n, 10), 60);
                string body;
                if (it.Ratio == null)
                {
                    body = new string('?', n - 2);
                }
                else
                {
                    int filled = Math.Clamp((int)Math.Round(it.Ratio.Value * (n - 2)), 0, n - 2);
                    body = new string('#', filled) + new string('-', n - 2 - filled);
                }
                string? rid = k == "range" ? g.MakeRegion(k, cx, cy) : null;
                g.Put(row, col, "[" + body + "]", fg, 1, rid, gap: sp);
                break;
            }
        }
    }

    /// <summary>Serialises the grid into rows of runs: [text, foreground, background, flags, regionId].</summary>
    public static List<List<object?[]>> ToRows(AsciiGrid g)
    {
        var rows = new List<List<object?[]>>(g.Rows);
        foreach (var line in g.Cells)
        {
            var runs = new List<object?[]>();
            StringBuilder? sb = null;
            string? fg = null, bg = null, rid = null;
            int fl = 0;

            void Flush()
            {
                if (sb != null) runs.Add(new object?[] { sb.ToString(), fg, bg, fl, rid });
            }

            foreach (var cell in line)
            {
                if (cell.Ch.Length == 0 && cell.K == 2) continue;      // covered by a wide character or by large text
                string? cbg = g.Rgb ? cell.Bg : null;
                if (cell.Scale > 1)      // large text is a run of its own: [..., size, cells covered]
                {
                    Flush();
                    sb = null;
                    runs.Add(new object?[] { cell.Ch, cell.Fg, cbg, cell.Fl, cell.R, cell.Scale, cell.Span });
                    continue;
                }
                if (sb != null && cell.Fg == fg && cbg == bg && cell.Fl == fl && cell.R == rid)
                {
                    sb.Append(cell.Ch);
                }
                else
                {
                    Flush();
                    sb = new StringBuilder(cell.Ch);
                    fg = cell.Fg; bg = cbg; fl = cell.Fl; rid = cell.R;
                }
            }
            Flush();
            rows.Add(runs);
        }
        return rows;
    }
}

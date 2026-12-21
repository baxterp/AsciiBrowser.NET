using System.Globalization;
using System.Text;

namespace AsciiBrowser.Core.Rendering;

/// <summary>One displayable character (a Unicode scalar, or one ASCII char) and how many terminal columns it occupies.</summary>
public readonly record struct Glyph(string Ch, int W);

public static class Glyphs
{
    /// <summary>Terminal display width of a Unicode scalar: 0 for combining/format characters, 2 for East Asian wide and emoji, otherwise 1.</summary>
    public static int Width(Rune r)
    {
        var cat = Rune.GetUnicodeCategory(r);
        if (cat == UnicodeCategory.NonSpacingMark ||
            cat == UnicodeCategory.EnclosingMark ||
            cat == UnicodeCategory.Format)
        {
            return 0;
        }
        return IsWide(r.Value) ? 2 : 1;
    }

    private static bool IsWide(int c) =>
        (c >= 0x1100 && c <= 0x115F) ||
        (c >= 0x2E80 && c <= 0xA4CF && c != 0x303F) ||
        (c >= 0xAC00 && c <= 0xD7A3) ||
        (c >= 0xF900 && c <= 0xFAFF) ||
        (c >= 0xFE30 && c <= 0xFE6F) ||
        (c >= 0xFF00 && c <= 0xFF60) ||
        (c >= 0xFFE0 && c <= 0xFFE6) ||
        (c >= 0x1F300 && c <= 0x1F64F) ||
        (c >= 0x1F900 && c <= 0x1F9FF) ||
        (c >= 0x20000 && c <= 0x3FFFD);

    /// <summary>Splits text into glyphs, dropping control and zero-width characters. In ASCII-only mode non-ASCII characters are
    /// decomposed (é -> e) and anything left over becomes '?'.</summary>
    public static List<Glyph> Clean(string s, bool asciiOnly)
    {
        var list = new List<Glyph>(s.Length);
        foreach (var rune in s.EnumerateRunes())
        {
            if (rune.Value < 32 || rune.Value == 127) continue;

            if (asciiOnly && !rune.IsAscii)
            {
                if (Width(rune) == 0) continue;
                var norm = rune.ToString().Normalize(NormalizationForm.FormKD);
                var added = false;
                foreach (var ch in norm)
                {
                    if (ch >= 32 && ch < 127)
                    {
                        list.Add(new Glyph(ch.ToString(), 1));
                        added = true;
                    }
                }
                if (!added) list.Add(new Glyph("?", 1));
                continue;
            }

            var w = Width(rune);
            if (w == 0) continue;
            list.Add(new Glyph(rune.ToString(), w));
        }
        return list;
    }
}

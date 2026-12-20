using System.Text.Json;

namespace AsciiBrowser.Web.Models;

public sealed class RenderSettings
{
    public string Mode { get; set; } = "hybrid";        // hybrid | semantic | screenshot
    public int Cols { get; set; } = 120;                // 80 | 120 | 160 | 240
    public int Rows { get; set; } = 40;
    public string Charset { get; set; } = "unicode";    // unicode | ascii
    public string Color { get; set; } = "theme";        // theme | rgb
    public string Palette { get; set; } = "classic";    // classic | magic | detailed | blocks
    public double Brightness { get; set; } = 1.0;
    public double Contrast { get; set; } = 1.0;
    public bool Invert { get; set; }

    public RenderSettings Clone() => (RenderSettings)MemberwiseClone();

    private static readonly HashSet<string> Modes = new() { "hybrid", "semantic", "screenshot" };
    private static readonly HashSet<string> Charsets = new() { "unicode", "ascii" };
    private static readonly HashSet<string> Colors = new() { "theme", "rgb" };
    private static readonly HashSet<string> Palettes = new() { "classic", "magic", "detailed", "blocks" };
    private static readonly HashSet<int> ColumnChoices = new() { 80, 120, 160, 240 };

    /// <summary>Sets a grid fitted to a device's screen, which need not be one of the column choices. Returns true if it changed.</summary>
    public bool Fit(int cols, int rows)
    {
        if (cols == Cols && rows == Rows) return false;
        (Cols, Rows) = (cols, rows);
        return true;
    }

    /// <summary>Applies a partial update from the client. Unknown keys and invalid values are ignored. Returns true if the grid size changed.</summary>
    public bool Apply(JsonElement update)
    {
        int oldCols = Cols, oldRows = Rows;
        if (update.ValueKind != JsonValueKind.Object) return false;

        foreach (var p in update.EnumerateObject())
        {
            var v = p.Value;
            switch (p.Name)
            {
                case "mode": if (v.ValueKind == JsonValueKind.String && Modes.Contains(v.GetString()!)) Mode = v.GetString()!; break;
                case "charset": if (v.ValueKind == JsonValueKind.String && Charsets.Contains(v.GetString()!)) Charset = v.GetString()!; break;
                case "color": if (v.ValueKind == JsonValueKind.String && Colors.Contains(v.GetString()!)) Color = v.GetString()!; break;
                case "palette": if (v.ValueKind == JsonValueKind.String && Palettes.Contains(v.GetString()!)) Palette = v.GetString()!; break;
                case "cols": if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var c) && ColumnChoices.Contains(c)) Cols = c; break;
                case "rows": if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var r) && r >= 20 && r <= 80) Rows = r; break;
                case "brightness": if (v.ValueKind == JsonValueKind.Number) Brightness = Math.Clamp(v.GetDouble(), 0.2, 3.0); break;
                case "contrast": if (v.ValueKind == JsonValueKind.Number) Contrast = Math.Clamp(v.GetDouble(), 0.2, 3.0); break;
                case "invert": if (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) Invert = v.GetBoolean(); break;
            }
        }
        return Cols != oldCols || Rows != oldRows;
    }
}

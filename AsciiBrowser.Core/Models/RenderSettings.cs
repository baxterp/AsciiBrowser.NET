using System.Text.Json;

namespace AsciiBrowser.Core.Models;

public sealed class RenderSettings
{
    public string Mode { get; set; } = "hybrid";        // hybrid | semantic | screenshot
    public int Cols { get; set; } = 120;                // fitted to the window or screen showing the session
    public int Rows { get; set; } = 40;
    public string Charset { get; set; } = "unicode";    // unicode | ascii
    public string Color { get; set; } = "theme";        // theme | rgb
    public string Palette { get; set; } = "detailed";       // classic | magic | detailed | blocks | hd
    public double Brightness { get; set; } = 1.0;
    public double Contrast { get; set; } = 1.0;
    public bool Invert { get; set; }

    /// <summary>Image detail: each character cell of an image is drawn as Detail x Detail smaller characters, in a font that many
    /// times smaller (1 is the normal size). The rest of the page is unaffected.</summary>
    public int Detail { get; set; } = 2;

    public RenderSettings Clone() => (RenderSettings)MemberwiseClone();

    private static readonly HashSet<string> Modes = new() { "hybrid", "semantic", "screenshot" };
    private static readonly HashSet<string> Charsets = new() { "unicode", "ascii" };
    private static readonly HashSet<string> Colors = new() { "theme", "rgb" };
    private static readonly HashSet<string> Palettes = new() { "classic", "magic", "detailed", "blocks", "hd" };

    /// <summary>Sets the grid size, fitted to the window or screen. Returns true if it changed.</summary>
    public bool Fit(int cols, int rows)
    {
        if (cols == Cols && rows == Rows) return false;
        (Cols, Rows) = (cols, rows);
        return true;
    }

    /// <summary>Applies a partial update from the client. Unknown keys and invalid values are ignored.</summary>
    public void Apply(JsonElement update)
    {
        if (update.ValueKind != JsonValueKind.Object) return;

        foreach (var p in update.EnumerateObject())
        {
            var v = p.Value;
            switch (p.Name)
            {
                case "mode": if (v.ValueKind == JsonValueKind.String && Modes.Contains(v.GetString()!)) Mode = v.GetString()!; break;
                case "charset": if (v.ValueKind == JsonValueKind.String && Charsets.Contains(v.GetString()!)) Charset = v.GetString()!; break;
                case "color": if (v.ValueKind == JsonValueKind.String && Colors.Contains(v.GetString()!)) Color = v.GetString()!; break;
                case "palette": if (v.ValueKind == JsonValueKind.String && Palettes.Contains(v.GetString()!)) Palette = v.GetString()!; break;
                case "brightness": if (v.ValueKind == JsonValueKind.Number) Brightness = Math.Clamp(v.GetDouble(), 0.2, 3.0); break;
                case "contrast": if (v.ValueKind == JsonValueKind.Number) Contrast = Math.Clamp(v.GetDouble(), 0.2, 3.0); break;
                case "detail": if (v.ValueKind == JsonValueKind.Number) Detail = Math.Clamp(v.GetInt32(), 1, 3); break;
                case "invert": if (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) Invert = v.GetBoolean(); break;
            }
        }
    }
}

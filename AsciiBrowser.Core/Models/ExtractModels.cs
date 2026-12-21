using System.Text.Json.Serialization;

namespace AsciiBrowser.Core.Models;

/// <summary>What Scripts/extract.js returns (as a JSON string) after walking the live Chromium DOM.</summary>
public sealed class ExtractResult
{
    [JsonPropertyName("items")] public List<ExtractItem> Items { get; set; } = new();
    [JsonPropertyName("pageBg")] public string PageBg { get; set; } = "#ffffff";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("scrollY")] public int ScrollY { get; set; }
    [JsonPropertyName("scrollMax")] public int ScrollMax { get; set; }
    [JsonPropertyName("editable")] public bool Editable { get; set; }
    [JsonPropertyName("vw")] public int Vw { get; set; }
    [JsonPropertyName("vh")] public int Vh { get; set; }
}

public sealed class ItemRegion
{
    [JsonPropertyName("k")] public string K { get; set; } = "";
    [JsonPropertyName("href")] public string? Href { get; set; }
}

public sealed class Sides
{
    [JsonPropertyName("t")] public bool T { get; set; }
    [JsonPropertyName("r")] public bool R { get; set; }
    [JsonPropertyName("b")] public bool B { get; set; }
    [JsonPropertyName("l")] public bool L { get; set; }

    public static Sides All() => new Sides { T = true, R = true, B = true, L = true };
}

/// <summary>One drawable thing: text line, control, border box, background, rule or image region. Which fields are set depends on <see cref="T"/>.</summary>
public sealed class ExtractItem
{
    [JsonPropertyName("t")] public string T { get; set; } = "";       // text | ctl | box | bg | hr | vis
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("w")] public double W { get; set; }
    [JsonPropertyName("h")] public double H { get; set; }
    [JsonPropertyName("s")] public string? S { get; set; }            // text content
    [JsonPropertyName("i")] public bool I { get; set; }               // italic
    [JsonPropertyName("st")] public bool St { get; set; }             // struck through
    [JsonPropertyName("sc")] public double Sc { get; set; }           // text size relative to a cell (0 or 1 = normal)
    [JsonPropertyName("col")] public int? Col { get; set; }           // set when centred text must start elsewhere
    [JsonPropertyName("c")] public string? C { get; set; }            // colour
    [JsonPropertyName("b")] public bool B { get; set; }               // bold
    [JsonPropertyName("u")] public bool U { get; set; }               // underline
    [JsonPropertyName("hd")] public int Hd { get; set; }              // heading level (0 = none)
    [JsonPropertyName("rg")] public ItemRegion? Rg { get; set; }      // link/button region
    [JsonPropertyName("sp")] public bool Sp { get; set; }             // there was a space before this item on the line
    [JsonPropertyName("sd")] public Sides? Sd { get; set; }           // box sides
    [JsonPropertyName("tbl")] public bool Tbl { get; set; }

    // controls
    [JsonPropertyName("k")] public string? K { get; set; }
    [JsonPropertyName("foc")] public bool Foc { get; set; }
    [JsonPropertyName("checked")] public bool Checked { get; set; }
    [JsonPropertyName("label")] public string? Label { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
    [JsonPropertyName("ph")] public string? Ph { get; set; }
    [JsonPropertyName("opts")] public List<string>? Opts { get; set; }
    [JsonPropertyName("sel")] public int Sel { get; set; }
    [JsonPropertyName("ratio")] public double? Ratio { get; set; }

    // images / canvas / svg / video
    [JsonPropertyName("tag")] public string? Tag { get; set; }
    [JsonPropertyName("src")] public string? Src { get; set; }
    [JsonPropertyName("alt")] public string? Alt { get; set; }
    [JsonPropertyName("loaded")] public bool Loaded { get; set; }
    [JsonPropertyName("cut")] public bool Cut { get; set; }
}

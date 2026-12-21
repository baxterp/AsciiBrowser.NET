namespace AsciiBrowser.Core.Models;

public sealed class TimingInfo
{
    public long Extract { get; set; }
    public long Compose { get; set; }
    public long Art { get; set; }
}

public sealed class StatusInfo
{
    public string? Url { get; set; }
    public string? Title { get; set; }
    public int ScrollY { get; set; }
    public int ScrollMax { get; set; }
    public bool Editable { get; set; }
    public string? Bg { get; set; }
    public int? Http { get; set; }
    public long NavMs { get; set; }
    public TimingInfo Timing { get; set; } = new();
    public string Mode { get; set; } = "hybrid";
    public int Cols { get; set; }
    public string? Error { get; set; }
    public RenderSettings Cfg { get; set; } = new();
}

/// <summary>Clickable thing sent to the browser (without its pixel position, which stays on the server).</summary>
public sealed class RegionInfo
{
    public string K { get; set; } = "";
    public string? Href { get; set; }
    public List<string>? Opts { get; set; }
    public int Sel { get; set; }
}

/// <summary>A picture drawn in a smaller font than the page, laid over the cells it covers (see RenderSettings.Detail). The
/// page keeps pictures it has already received by Key, so Lines is only sent the first time.</summary>
public sealed class ImageOverlay
{
    public string Key { get; set; } = "";
    public int R { get; set; }          // first cell row and column
    public int C { get; set; }
    public int Rows { get; set; }       // size in cells
    public int Cols { get; set; }
    public int K { get; set; }          // characters per cell, across and down
    public List<List<object?[]>>? Lines { get; set; }       // Rows * K lines of runs, in the same form as the page's rows
}

/// <summary>One frame pushed over SignalR. Rows only contains rows that changed unless Full is true.
/// Each row is a list of runs: [text, foreground, background, flags(1 bold, 2 underline, 4 inverse), regionId].</summary>
public sealed class FramePayload
{
    public int Id { get; set; }
    public bool Full { get; set; }
    public bool Unchanged { get; set; }
    public Dictionary<int, List<object?[]>>? Rows { get; set; }
    public Dictionary<string, RegionInfo>? Regions { get; set; }
    public List<ImageOverlay>? Imgs { get; set; }
    public int Cols { get; set; }
    public int NRows { get; set; }
    public int Bytes { get; set; }
    public StatusInfo Status { get; set; } = new();
}

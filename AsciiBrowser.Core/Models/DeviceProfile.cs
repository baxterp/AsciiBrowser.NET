using AsciiBrowser.Core.Rendering;

namespace AsciiBrowser.Core.Models;

/// <summary>A touch device (phone or tablet) as reported by the page. Desktop browsers have no profile; their page sends the grid size itself.</summary>
/// <param name="Width">Width of the terminal area in CSS pixels.</param>
/// <param name="Height">Height of the terminal area in CSS pixels.</param>
public sealed record DeviceProfile(int Width, int Height, bool Tablet)
{
    public int Cols => Math.Clamp(Width / CellMetrics.W, 40, 240);
    public int Rows => Math.Clamp(Height / CellMetrics.H, 12, 120);

    public string UserAgent(string browserVersion) =>
        "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/" + browserVersion.Split('.')[0] + ".0.0.0 " +
        (Tablet ? "" : "Mobile ") + "Safari/537.36";
}

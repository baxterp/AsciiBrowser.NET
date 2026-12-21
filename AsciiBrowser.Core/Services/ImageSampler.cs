using Microsoft.Playwright;

namespace AsciiBrowser.Core.Services;

/// <summary>Downscales regions of a screenshot to one pixel per character cell. Chromium does the decoding and resizing
/// (in a hidden scratch page), so no native image library is needed on the server.</summary>
public sealed class ImageSampler
{
    private readonly IPage _page;

    private const string LoadScript = @"async (b64) => {
        const img = new Image();
        img.src = 'data:image/png;base64,' + b64;
        await img.decode();
        window.__shot = img;
        return img.naturalWidth + 'x' + img.naturalHeight;
    }";

    private const string SampleScript = @"([sx, sy, sw, sh, cols, rows]) => {
        const img = window.__shot;
        const c = document.createElement('canvas');
        c.width = cols; c.height = rows;
        const x = c.getContext('2d', { willReadFrequently: true });
        x.imageSmoothingEnabled = true;
        x.imageSmoothingQuality = 'high';
        x.fillStyle = '#fff';
        x.fillRect(0, 0, cols, rows);
        x.drawImage(img, sx, sy, sw, sh, 0, 0, cols, rows);
        const d = x.getImageData(0, 0, cols, rows).data;
        let s = '';
        for (let i = 0; i < d.length; i += 8192) s += String.fromCharCode.apply(null, d.subarray(i, i + 8192));
        return btoa(s);
    }";

    public ImageSampler(IPage scratchPage)
    {
        _page = scratchPage;
    }

    /// <summary>Loads a PNG screenshot into the scratch page. Returns its pixel size.</summary>
    public async Task<(int Width, int Height)> LoadAsync(byte[] png)
    {
        string size = await _page.EvaluateAsync<string>(LoadScript, Convert.ToBase64String(png));
        var parts = size.Split('x');
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }

    /// <summary>Returns cols*rows RGBA pixels (row-major) for the given source rectangle of the loaded screenshot.</summary>
    public async Task<byte[]> SampleAsync(double sx, double sy, double sw, double sh, int cols, int rows)
    {
        string b64 = await _page.EvaluateAsync<string>(SampleScript, new double[] { sx, sy, sw, sh, cols, rows });
        return Convert.FromBase64String(b64);
    }
}

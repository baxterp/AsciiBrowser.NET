namespace AsciiBrowser.Core.Options;

/// <summary>Bound from the "AsciiBrowser" section of appsettings.json.</summary>
public sealed class AsciiBrowserOptions
{
    public int MaxSessions { get; set; } = 8;
    public int SessionTtlMinutes { get; set; } = 15;
    public int NavTimeoutSeconds { get; set; } = 20;
    public int FramePumpMs { get; set; } = 1500;

    /// <summary>Page a new session opens on. Empty shows the built-in welcome page.</summary>
    public string? StartUrl { get; set; } = "https://www.bbc.co.uk";

    /// <summary>Download Chromium automatically the first time it is needed.</summary>
    public bool AutoInstallChromium { get; set; } = true;

    /// <summary>Folder for Chromium downloads (sets PLAYWRIGHT_BROWSERS_PATH). Useful under IIS, where the app pool identity has no user profile.</summary>
    public string? BrowsersPath { get; set; }

    /// <summary>Pass --no-sandbox to Chromium. Needed when running as root or in some IIS/container setups.</summary>
    public bool DisableSandbox { get; set; } = false;
}

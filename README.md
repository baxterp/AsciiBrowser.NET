# ASCII Browser (ASP.NET Core MVC / C#)

Renders real websites as interactive ASCII pages. Chromium (through Microsoft Playwright for .NET) runs the page, including JavaScript
and CSS, and does all the layout. The C# code turns what Chromium laid out into a character grid, converts images, canvas, SVG and
video regions into ASCII art, and streams only the changed rows to a retro terminal page over SignalR.

- ASP.NET Core MVC (Razor view) + SignalR, `net10.0`, C# with nullable reference types
- One NuGet dependency: `Microsoft.Playwright`
- No Python, no native image libraries, no JavaScript frameworks

## Requirements

- .NET 10 SDK (to build) or the ASP.NET Core 10 runtime / Hosting Bundle (to run a published copy)
- Internet access the first time, to restore NuGet packages and download Chromium (about 150 MB)

Using an older .NET? The code uses no .NET 10-only APIs. Change `<TargetFramework>` in `AsciiBrowser.Web/AsciiBrowser.Web.csproj` to `net8.0` or `net9.0`.

## Run it (development)

    cd AsciiBrowser.Web
    dotnet run

Open http://localhost:5080. The first page load downloads Chromium automatically (`AutoInstallChromium`), which takes a minute.
To do it up front instead: `dotnet run -- --install-browsers` (add `--with-deps` on Linux to install system libraries; needs root).

Try the demo pages by entering `localhost:5080/demo/index.html` in the address bar.

Visual Studio: open `AsciiBrowser.sln` and press F5.

## Desktop app (Windows)

`AsciiBrowser.Desktop` is a WPF app that runs the site inside its own process (Kestrel on a random loopback port, usable only by
its window) and shows it in WebView2, so no hosted site is needed. Set it as the startup project and press F5.
To publish it with the .NET runtime and Chromium included:

    dotnet publish AsciiBrowser.Desktop -p:PublishProfile=FolderProfile

The result is in `publish-desktop`. Users need only the Microsoft Edge WebView2 Runtime, which Windows 11 includes.

## Publish and host on IIS (Windows)

1. Install the **ASP.NET Core Hosting Bundle** (.NET 10) on the server, and enable the **WebSocket Protocol** Windows feature (SignalR falls back to slower transports without it).
2. Publish:  `dotnet publish AsciiBrowser.Web -c Release -o publish`
3. In IIS Manager, create a site (or application) pointing at the `publish` folder. Use an application pool with **No Managed Code**.
4. Publishing on Windows puts Chromium in `publish\chromium`, so the server needs no download. Copy the whole `publish` folder and leave
   `BrowsersPath` as `null`. To keep Chromium elsewhere, publish with `-p:IncludeChromium=false`, set `BrowsersPath`, and give the app pool
   identity (`IIS AppPool\<pool name>`) **modify** permission on that folder.
5. If pages fail with a Chromium sandbox error under IIS, set `"DisableSandbox": true` (see the warning below).
6. Under a virtual directory (for example `/ascii`) it works unchanged; all URLs are relative to the application root.

Linux: publish the same way and run behind nginx/Apache with WebSocket proxying, or use Docker.

## Docker

    docker compose up --build

Published on http://127.0.0.1:8080. The Dockerfile installs Chromium and its system libraries during the build.

## Phones and tablets

Devices with a touch screen as their main pointer get a remote browser sized to their own screen (7 x 14 pixels per character), with a
mobile or tablet user agent and touch events, so sites serve their small-screen layouts. Rotating the device reflows the page. Swipe
to scroll, tap to click, pinch to zoom. The keyboard opens when you tap a text field (or with the KB button); `=` shows the options.
Chromium's `isMobile` mode is not used, so a site without a viewport tag is laid out at the screen's width rather than shrunk to fit.

## Configuration (`appsettings.json`, section `AsciiBrowser`)

| Setting | Default | Meaning |
|---|---|---|
| `MaxSessions` | 8 | Concurrent browsing sessions; the least recently used idle one is closed when exceeded |
| `SessionTtlMinutes` | 15 | Idle time before a session nobody is connected to is closed |
| `StartUrl` | https://www.bbc.co.uk | Page a new session opens on; empty for the built-in welcome page |
| `NavTimeoutSeconds` | 20 | Page load timeout |
| `FramePumpMs` | 1500 | How often connected sessions are checked for page changes |
| `AutoInstallChromium` | true | Download Chromium on first use if missing |
| `BrowsersPath` | null | Folder for Chromium (`PLAYWRIGHT_BROWSERS_PATH`) |
| `DisableSandbox` | false | Pass `--no-sandbox` to Chromium (needed as root / in some containers) |

## Using it

Type a URL or search terms in the address bar. Click links, buttons, checkboxes and fields with the mouse; click a field, then type
(the status bar shows TYPING). Mouse wheel, arrows, Page Up/Down, Space, Home/End scroll. Tab and Enter go to the page. Dropdowns open
a list. Modes: Hybrid (default), Semantic (no art), Screenshot (the whole viewport as art). Unicode or strict
ASCII, full RGB (default) or theme colours, HD half-blocks (two pixels per character, default) or four density palettes, brightness/contrast/invert, four terminal looks, optional CRT effect.
`GET /api/metrics` shows average navigation, extraction, image-conversion and composition times, frame size and cache hit rate.

## How it works

The grid is fitted to the window, so on desktop the remote page is laid out at the window's size and CSS breakpoints behave as usual. One character cell is 7 x 14 CSS pixels of the remote page. Chromium's viewport is set to `cols*7` by `rows*14`, so it reflows the page to terminal width and
converting a pixel position to a cell is a division. There is no HTML/CSS engine in this project.

    AsciiBrowser.Web
    ├─ Scripts/extract.js            runs inside Chromium: visible text lines, controls, borders, backgrounds, image regions (paint-order aware)
    ├─ Rendering/                    AsciiGrid (framebuffer), AsciiRenderer (items -> cells), ImageAscii (pixels -> characters), Glyphs (Unicode widths)
    ├─ Services/ChromiumHost         one shared Chromium process
    ├─ Services/BrowserSession       one isolated browser context per user: navigation, native mouse/keyboard input, frame diffing
    ├─ Services/ImageSampler         downscales screenshot regions to one pixel per cell using Chromium itself
    ├─ Services/SessionManager       session lifetime, limits, cleanup; BackgroundServices (FramePump, SessionReaper)
    ├─ Hubs/BrowserHub               SignalR commands in, "frame" messages out
    ├─ Controllers/                  HomeController (the page), ApiController (/api/stop, /api/metrics)
    └─ Views, wwwroot                Razor view, terminal UI (vanilla JS), vendored SignalR client

Clicks are sent to Chromium as real mouse events at the element's position and typing uses the real keyboard, so sites keep their own
behaviour. Each user's session is a separate browser context, so cookies and logins are never shared between users.

## Differences from the original specification

- **ASCII Magic is not used.** It is a Python library and this project must host on ASP.NET without Python. `ImageAscii` re-implements
  its approach (brightness of each downscaled pixel indexes a density ramp; each cell keeps its pixel colour) and adds brightness,
  contrast, invert and custom ramps. Output will resemble ASCII Magic's but is not identical.
- Single web project with folders for the layers, rather than separate Core / Infrastructure projects.
- No security layer, as requested (see below). No test project, as specified.

## Security warning

There is no URL validation. Anyone who can reach the site can make the **server** fetch any address, including `localhost`, your internal
network, and cloud metadata endpoints, and `file://` URLs. Do not expose it to the internet as is. At minimum put it behind
authentication, or restrict it to a trusted network. `DisableSandbox` removes Chromium's own isolation, so only enable it when required.

## Verification status

The project was written without access to NuGet, so these results come from a partial check, not a full run:

- Compiled with the .NET 10 SDK against a stand-in for the Playwright API (not the real NuGet package).
- The renderer was run on real Chromium output from the demo pages: wrapping, links, forms, tables with correct junctions, lists, progress bars, image art, modal occlusion, strict ASCII, RGB colour, wide characters.
- The app was started and its page, static files, SignalR connection and hub call were exercised, up to the point where Chromium is launched.
- **Not run:** the real `Microsoft.Playwright` calls (launching Chromium, navigation, clicks, typing, screenshots, sampling), the Docker build, IIS hosting, Linux.

## Known limitations

- Layout is approximate: proportional text is placed on a monospace grid, so spacing is uneven and tall line heights leave blank rows.
- Web components (shadow DOM), icon-font and absolutely positioned `::before`/`::after` content and cross-origin iframe content are not extracted.
- Video is a single frame, refreshed when the page changes. Native `<select>` is emulated with a list.
- Sessions live in memory in one process; do not run several instances behind a load balancer without sticky sessions.
- The Playwright package version is floating (`1.*`); pin it in the `.csproj` once you have a working build.

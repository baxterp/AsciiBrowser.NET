using AsciiBrowser.Web.Hubs;
using AsciiBrowser.Core.Options;
using AsciiBrowser.Core.Services;

namespace AsciiBrowser.Web;

/// <summary>Builds the web application. Used by this project's Program; the browsing itself is done by AsciiBrowser.Core.</summary>
public static class AsciiBrowserServer
{
    /// <param name="first">Adds middleware that must run before everything else, such as the desktop app's access check.</param>
    public static WebApplication Build(WebApplicationBuilder builder, Action<WebApplication>? first = null)
    {
        builder.Services.Configure<AsciiBrowserOptions>(builder.Configuration.GetSection("AsciiBrowser"));
        builder.Services.AddControllersWithViews();
        builder.Services.AddSignalR();

        // The engine (sessions, Chromium, idle cleanup, change detection) lives in AsciiBrowser.Core and is shared with the desktop app.
        builder.Services.AddSingleton<RenderMetrics>();
        builder.Services.AddSingleton<BrowserEngine>();
        builder.Services.AddSingleton<HubConnections>();

        var app = builder.Build();
        first?.Invoke(app);

        app.UseStaticFiles();
        app.UseRouting();

        app.MapControllerRoute(
            name: "default",
            pattern: "{controller=Home}/{action=Index}/{id?}");
        app.MapHub<BrowserHub>("/hub");
        return app;
    }
}

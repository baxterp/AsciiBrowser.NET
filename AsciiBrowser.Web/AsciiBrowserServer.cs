using AsciiBrowser.Web.Hubs;
using AsciiBrowser.Core.Options;
using AsciiBrowser.Core.Services;
using AsciiBrowser.Web.Services;

namespace AsciiBrowser.Web;

/// <summary>Builds the web application. Used by this project's Program and by the desktop app, which hosts it in-process.</summary>
public static class AsciiBrowserServer
{
    /// <param name="first">Adds middleware that must run before everything else, such as the desktop app's access check.</param>
    public static WebApplication Build(WebApplicationBuilder builder, Action<WebApplication>? first = null)
    {
        builder.Services.Configure<AsciiBrowserOptions>(builder.Configuration.GetSection("AsciiBrowser"));
        builder.Services.AddControllersWithViews();
        builder.Services.AddSignalR();

        builder.Services.AddSingleton<RenderMetrics>();
        builder.Services.AddSingleton<ChromiumHost>();
        builder.Services.AddSingleton<SessionManager>();
        builder.Services.AddHostedService<SessionReaper>();
        builder.Services.AddHostedService<FramePump>();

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

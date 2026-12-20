using AsciiBrowser.Web.Hubs;
using AsciiBrowser.Web.Options;
using AsciiBrowser.Web.Services;

// "dotnet AsciiBrowser.Web.dll --install-browsers [--with-deps]" downloads Chromium and exits (used by the Dockerfile and for first-time setup).
if (args.Contains("--install-browsers"))
{
    var installArgs = new[] { "install" }
        .Concat(args.Where(a => a is "--with-deps" or "--only-shell"))
        .Append("chromium")
        .ToArray();
    Environment.Exit(Microsoft.Playwright.Program.Main(installArgs));
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<AsciiBrowserOptions>(builder.Configuration.GetSection("AsciiBrowser"));
builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();

builder.Services.AddSingleton<RenderMetrics>();
builder.Services.AddSingleton<ChromiumHost>();
builder.Services.AddSingleton<SessionManager>();
builder.Services.AddHostedService<SessionReaper>();
builder.Services.AddHostedService<FramePump>();

var app = builder.Build();

app.UseStaticFiles();
app.UseRouting();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");
app.MapHub<BrowserHub>("/hub");

app.Run();

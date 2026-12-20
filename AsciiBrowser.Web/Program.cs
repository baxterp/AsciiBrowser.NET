using AsciiBrowser.Web;

// "dotnet AsciiBrowser.Web.dll --install-browsers [--with-deps]" downloads Chromium and exits (used by the Dockerfile and for first-time setup).
if (args.Contains("--install-browsers"))
{
    var installArgs = new[] { "install" }
        .Concat(args.Where(a => a is "--with-deps" or "--only-shell"))
        .Append("chromium")
        .ToArray();
    Environment.Exit(Microsoft.Playwright.Program.Main(installArgs));
}

var app = AsciiBrowserServer.Build(WebApplication.CreateBuilder(args));

app.Run();

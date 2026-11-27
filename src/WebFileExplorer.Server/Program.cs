using WebFileExplorer.Server;
using WebFileExplorer.Server.Configuration;
using WebFileExplorer.Server.Services;

var builder = WebApplication.CreateBuilder(args);

var boundUrls = builder.WebHost.ConfigureNetworkBindings(builder.Configuration, builder.Environment.IsDevelopment());

builder.Services.AddControllersWithViews();
builder.Services.AddRazorPages();

// Configure Explorer Options
builder.Services.Configure<ExplorerOptions>(builder.Configuration.GetSection(ExplorerOptions.SectionName));
builder.Services.AddSingleton<IFileSystemProvider, FileSystemProvider>();
builder.Services.AddSingleton<IArchiveService, ArchiveService>();
builder.Services.AddSingleton<IWindowsShellService, WindowsShellService>();
builder.Services.AddSingleton<IRecycleBinService, RecycleBinService>();

var app = builder.Build();

app.Logger.LogInformation("Binding to allowed local address(es): {Urls}", string.Join(", ", boundUrls));

if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}

// IP allow-list must run before serving static client assets so unauthorized
// callers cannot retrieve the Blazor WASM payload either.
app.UseMiddleware<AllowedIPMiddleware>();
app.UseMiddleware<SameOriginCsrfMiddleware>();

app.UseBlazorFrameworkFiles();
app.MapStaticAssets();

app.UseRouting();
app.MapRazorPages();
app.MapControllers();
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program { }

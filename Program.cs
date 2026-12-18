using HexCasa.Components;
using HexCasa.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpClient("CasaOs", client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
});

builder.Services.AddScoped<CasaOsSessionState>();
builder.Services.AddScoped<CasaOsApiClient>();
builder.Services.AddScoped<SshDriveControlService>();
builder.Services.AddScoped<SshTerminalService>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapGet("/health", () => Results.Ok(new { status = "ok", app = "HexCasa" }));

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

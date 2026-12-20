using HexCasa.Components;
using HexCasa.Services;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpClient("CasaOs", client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
});
builder.Services.AddHttpClient("CasaOsFiles", client =>
{
    client.Timeout = TimeSpan.FromMinutes(15);
});
builder.Services.AddHttpClient("OutboundSafe", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<AppVersionService>();
builder.Services.AddSingleton<RemoteAccessService>();
builder.Services.AddSingleton<LocalSessionTokenStore>();
builder.Services.AddSingleton<HexCasaUserStore>();
builder.Services.AddSingleton<WebBookmarkStore>();
builder.Services.AddSingleton<AlertChannelStore>();
builder.Services.AddSingleton<AlertDispatcherService>();
builder.Services.AddSingleton<HealthAlertEvaluator>();
builder.Services.AddSingleton<DiagnosticLogService>();
builder.Services.AddSingleton<ILoggerProvider, DiagnosticLoggerProvider>();
builder.Services.AddSingleton<FileDownloadTokenStore>();
builder.Services.AddSingleton<LogDownloadTokenStore>();
builder.Services.AddSingleton<SshKnownHostsStore>();
builder.Services.AddScoped<CasaOsSessionState>();
builder.Services.AddScoped<CasaOsApiClient>();
builder.Services.AddScoped<OctoHomeNativeBackend>();
builder.Services.AddScoped<ISystemBackend>(sp =>
{
    var mode = Environment.GetEnvironmentVariable("HEXCASA_BACKEND")
        ?? builder.Configuration["HexCasa:BackendMode"]
        ?? "CasaOs";
    return mode.Equals("OctoHome", StringComparison.OrdinalIgnoreCase)
        ? sp.GetRequiredService<OctoHomeNativeBackend>()
        : sp.GetRequiredService<CasaOsApiClient>();
});
builder.Services.AddScoped<SshDriveControlService>();
builder.Services.AddScoped<StoragePoolService>();
builder.Services.AddScoped<SshTerminalService>();

var app = builder.Build();

// Support reverse proxies (Cloudflare Tunnel, Nginx, Caddy, Tailscale Serve)
// Default: trust loopback (127.0.0.1 / ::1) only so spoofed X-Forwarded-For headers cannot bypass LAN-only rules.
// Configure additional trusted proxy IPs or CIDRs via HEXCASA_TRUSTED_PROXIES (comma-separated).
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
var trustedProxiesRaw = Environment.GetEnvironmentVariable("HEXCASA_TRUSTED_PROXIES")
    ?? builder.Configuration["HexCasa:TrustedProxies"];
if (!string.IsNullOrWhiteSpace(trustedProxiesRaw))
{
    foreach (var entry in trustedProxiesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (entry.Contains('/') && System.Net.IPNetwork.TryParse(entry, out var network))
        {
            forwardedHeaders.KnownIPNetworks.Add(network);
        }
        else if (System.Net.IPAddress.TryParse(entry, out var proxyIp))
        {
            forwardedHeaders.KnownProxies.Add(proxyIp);
        }
    }
}
app.UseForwardedHeaders(forwardedHeaders);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapGet("/health", (AppVersionService ver) => Results.Ok(new { status = "ok", app = "HexCasa", version = ver.CurrentVersion }));

app.MapGet("/api/logs/download/{token}", (
    string token,
    LogDownloadTokenStore logTokens,
    DiagnosticLogService diag,
    AppVersionService ver,
    HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    if (!logTokens.TryConsume(token))
        return Results.Unauthorized();

    var text = diag.ExportAllLogsText(ver.CurrentVersion);
    var fileName = $"hexcasa-logs-{DateTime.UtcNow:yyyyMMdd-HHmm}.log";
    return Results.File(System.Text.Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8", fileName);
});

app.MapGet("/api/files/download/{token}", async (
    string token,
    bool? inline,
    FileDownloadTokenStore store,
    IHttpClientFactory httpFactory,
    HttpContext ctx) =>
{
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers.CacheControl = "no-store";

    if (!store.TryGet(token, out var grant) || grant is null)
        return Results.NotFound("Download link expired or invalid.");

    var fileName = Path.GetFileName(grant.FilePath.TrimEnd('/'));
    if (string.IsNullOrWhiteSpace(fileName)) fileName = "download";

    var client = httpFactory.CreateClient("CasaOsFiles");
    using var req = new HttpRequestMessage(HttpMethod.Get,
        $"{grant.ServerUrl}/v1/file?path={Uri.EscapeDataString(grant.FilePath)}");
    if (!string.IsNullOrWhiteSpace(grant.AccessToken))
        req.Headers.TryAddWithoutValidation("Authorization", grant.AccessToken);

    var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
    if (!resp.IsSuccessStatusCode)
    {
        resp.Dispose();
        return Results.StatusCode((int)resp.StatusCode);
    }

    // Never trust upstream CasaOS Content-Type; only allow a strict safe MIME allowlist for inline previews.
    // Active content (.svg, .html, .htm, .xml, etc.) is always forced to attachment + application/octet-stream.
    var safeInlineMime = GetSafeInlineMimeType(fileName);

    ctx.Response.RegisterForDispose(resp);
    var stream = await resp.Content.ReadAsStreamAsync(ctx.RequestAborted);
    if (inline == true && safeInlineMime is not null)
        return Results.Stream(stream, safeInlineMime);

    return Results.Stream(stream, safeInlineMime ?? "application/octet-stream", fileName);
});

static string? GetSafeInlineMimeType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
{
    ".png" => "image/png",
    ".jpg" or ".jpeg" => "image/jpeg",
    ".gif" => "image/gif",
    ".webp" => "image/webp",
    ".pdf" => "application/pdf",
    ".mp4" => "video/mp4",
    ".webm" => "video/webm",
    ".mp3" => "audio/mpeg",
    ".wav" => "audio/wav",
    ".txt" or ".md" or ".log" or ".yml" or ".yaml" or ".conf" or ".sh" or ".env" or ".ini" or ".csv" or ".json" => "text/plain; charset=utf-8",
    _ => null
};

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

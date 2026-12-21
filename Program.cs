using System.Security.Claims;
using HexCasa.Components;
using HexCasa.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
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
}).ConfigurePrimaryHttpMessageHandler(() => SsrfGuard.CreateSafeHandler(allowPrivate: false));
builder.Services.AddHttpClient("OutboundWebhooks", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(() => SsrfGuard.CreateSafeHandler(allowPrivate: SsrfGuard.AllowPrivateWebhooks));

builder.Services.AddHttpContextAccessor();

var dpKeysDir = Directory.Exists("/app/data")
    ? "/app/data/dp-keys"
    : Path.Combine(builder.Environment.ContentRootPath, "data", "dp-keys");
Directory.CreateDirectory(dpKeysDir);
if (!OperatingSystem.IsWindows())
{
    try { File.SetUnixFileMode(dpKeysDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); } catch { }
}
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dpKeysDir))
    .SetApplicationName("HexCasa");

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "hexcasa.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Cookie.IsEssential = true;
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
        options.LoginPath = "/login";
    });
builder.Services.AddAuthorization();
builder.Services.AddSingleton<AppVersionService>();
builder.Services.AddSingleton<RemoteAccessService>();
builder.Services.AddSingleton<ServerSessionStore>();
builder.Services.AddSingleton<LoginRateLimiter>();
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
app.Use(async (ctx, next) =>
{
    ctx.Response.OnStarting(() =>
    {
        var headers = ctx.Response.Headers;
        headers.TryAdd("X-Content-Type-Options", "nosniff");
        headers.TryAdd("X-Frame-Options", "DENY");
        headers.TryAdd("Referrer-Policy", "no-referrer");
        if (!headers.ContainsKey("Content-Security-Policy"))
        {
            headers["Content-Security-Policy"] =
                "default-src 'self'; " +
                "script-src 'self' 'unsafe-inline'; " +
                "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
                "font-src 'self' https://fonts.gstatic.com data:; " +
                "img-src 'self' data: blob: https: http:; " +
                "connect-src 'self' ws: wss:; " +
                "frame-ancestors 'none'; " +
                "base-uri 'self'; " +
                "form-action 'self'";
        }
        return Task.CompletedTask;
    });
    await next();
});
app.UseAuthentication();
app.UseAuthorization();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapGet("/health", (AppVersionService ver) => Results.Ok(new { status = "ok", app = "HexCasa", version = ver.CurrentVersion }));

app.MapGet("/auth/complete/{ticket}", async (
    string ticket,
    ServerSessionStore serverSessions,
    HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    if (!serverSessions.TryConsumeExchangeTicket(ticket, out var sessionId) ||
        !serverSessions.TryGet(sessionId, out var record) ||
        record is null)
    {
        return Results.Redirect("/login");
    }

    var claims = new List<Claim>
    {
        new("hexcasa_sid", sessionId),
        new(ClaimTypes.Name, record.Username)
    };
    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    var principal = new ClaimsPrincipal(identity);

    await ctx.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        principal,
        new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = record.ExpiresAtUtc
        });

    return Results.Redirect("/");
});

app.MapGet("/auth/logout", async (
    ServerSessionStore serverSessions,
    FileDownloadTokenStore fileTokens,
    LogDownloadTokenStore logTokens,
    HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var sid = ctx.User?.FindFirst("hexcasa_sid")?.Value;
    if (!string.IsNullOrWhiteSpace(sid))
    {
        fileTokens.RevokeSession(sid);
        logTokens.RevokeSession(sid);
        serverSessions.RevokeSession(sid);
    }

    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
});

app.MapGet("/api/logs/download/{token}", (
    string token,
    LogDownloadTokenStore logTokens,
    ServerSessionStore serverSessions,
    DiagnosticLogService diag,
    AppVersionService ver,
    HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var activeSessionId = ctx.User?.FindFirst("hexcasa_sid")?.Value;
    if (string.IsNullOrWhiteSpace(activeSessionId) || !serverSessions.TryGet(activeSessionId, out _))
        return Results.Unauthorized();

    if (!logTokens.TryConsumeForSession(token, activeSessionId))
        return Results.Unauthorized();

    var text = diag.ExportAllLogsText(ver.CurrentVersion);
    var fileName = $"hexcasa-logs-{DateTime.UtcNow:yyyyMMdd-HHmm}.log";
    return Results.File(System.Text.Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8", fileName);
});

app.MapGet("/api/files/download/{token}", async (
    string token,
    bool? inline,
    FileDownloadTokenStore store,
    ServerSessionStore serverSessions,
    IHttpClientFactory httpFactory,
    HttpContext ctx) =>
{
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers.CacheControl = "no-store";

    var activeSessionId = ctx.User?.FindFirst("hexcasa_sid")?.Value;
    if (string.IsNullOrWhiteSpace(activeSessionId) || !serverSessions.TryGet(activeSessionId, out _))
        return Results.Unauthorized();

    if (!store.TryGetForSession(token, activeSessionId, out var grant) || grant is null)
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

    // Chromium's built-in PDF viewer refuses to render under a `sandbox` CSP directive;
    // relax only to `default-src 'none'; frame-ancestors 'self'` for inline PDFs.
    if (inline == true && safeInlineMime == "application/pdf")
    {
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'self'";
        ctx.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    }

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

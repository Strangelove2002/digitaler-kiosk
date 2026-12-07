using System.Security.Claims;
using Kiosk.Core;
using Kiosk.Core.Models;
using Kiosk.Data.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Kiosk.Web;

/// <summary>
/// Eingebetteter Webserver (Kestrel) für die Kunden-Web-App. Lässt sich starten und stoppen,
/// damit die Desktop-Oberfläche später Port und Netzwerkzugriff zur Laufzeit ändern kann.
/// </summary>
public sealed class KioskWebHost : IAsyncDisposable
{
    private readonly ArticleService _articles;
    private readonly OrderService _orders;
    private readonly UserService _users;
    private readonly StockService _stock;
    private readonly AuditService _audit;
    private readonly AvatarStore _avatars;
    private readonly DebtService _debts;
    private readonly ReportService _reports;
    private readonly FavoriteService _favorites;
    private readonly SupplierService _suppliers;
    private readonly RatingService _ratings;
    private readonly WishService _wishes;
    private readonly CommunityService _community;
    private readonly TabletService _tablets;
    private readonly PrivacyStore _privacy;
    private readonly FeatureStore _features;
    private WebApplication? _app;

    public KioskWebHost(ArticleService articles, OrderService orders, UserService users,
        StockService stock, AuditService audit, AvatarStore avatars, DebtService debts,
        ReportService reports, FavoriteService favorites, SupplierService suppliers, RatingService ratings,
        WishService wishes, CommunityService community, TabletService tablets)
    {
        _tablets = tablets;
        _community = community;
        _wishes = wishes;
        _ratings = ratings;
        _privacy = new PrivacyStore(Path.GetDirectoryName(Path.GetFullPath(avatars.Folder))!);
        _features = new FeatureStore(Path.GetDirectoryName(Path.GetFullPath(avatars.Folder))!);
        _suppliers = suppliers;
        _reports = reports;
        _favorites = favorites;
        _debts = debts;
        _avatars = avatars;
        _articles = articles;
        _orders = orders;
        _users = users;
        _stock = stock;
        _audit = audit;
    }

    public bool IsRunning => _app is not null;

    public static bool IsPortInUse(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse }) return true;
            if (e.GetType().Name == "AddressInUseException") return true;
        }
        return false;
    }

    public async Task<Result> StartAsync(ServerSettings settings)
    {
        if (_app is not null) return Result.Success();
        if (settings.Port is < 1024 or > 65535)
            return Result.Fail("Der Port muss zwischen 1024 und 65535 liegen.");

        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!Directory.Exists(webRoot))
            return Result.Fail($"Die Weboberfläche wurde nicht gefunden: {webRoot}");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = webRoot
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(o =>
        {
            if (settings.LanAccess) o.ListenAnyIP(settings.Port);
            else o.ListenLocalhost(settings.Port);
        });

        builder.Services.AddSingleton(_articles);
        builder.Services.AddSingleton(_orders);
        builder.Services.AddSingleton(_users);
        builder.Services.AddSingleton(_stock);
        builder.Services.AddSingleton(_audit);
        builder.Services.AddSingleton(_avatars);
        builder.Services.AddSingleton(_debts);
        builder.Services.AddSingleton(_reports);
        builder.Services.AddSingleton(_favorites);
        builder.Services.AddSingleton(_suppliers);
        builder.Services.AddSingleton(_ratings);
        builder.Services.AddSingleton(_wishes);
        builder.Services.AddSingleton(_community);
        builder.Services.AddSingleton(_tablets);
        builder.Services.AddSingleton<TabletSessions>();
        builder.Services.AddSingleton(_privacy);
        builder.Services.AddSingleton(_features);

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.Name = "kiosk.auth";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };

            // Gesperrte oder gelöschte Konten verlieren sofort den Zugang. Nach einem Passwort-Reset
            // durch den Admin muss man sich neu anmelden, damit die Passwortwechsel-Pflicht greift.
            o.Events.OnValidatePrincipal = async c =>
            {
                var users = c.HttpContext.RequestServices.GetRequiredService<UserService>();
                User? user = null;
                if (int.TryParse(ApiEndpoints.ClaimValue(c.Principal, ClaimTypes.NameIdentifier), out var uid))
                    user = await users.GetAsync(uid);

                var stale = user is not null && user.MustChangePassword
                            && ApiEndpoints.ClaimValue(c.Principal, ApiEndpoints.MustChangeClaim) != "1";
                // Rolle geändert (z. B. Admin-Rechte entzogen): sofort neu anmelden, damit alte Rechte nicht weitergelten
                if (user is not null && ApiEndpoints.ClaimValue(c.Principal, ClaimTypes.Role) != user.Role.ToString())
                    stale = true;
                if (user is null || user.IsLocked || stale)
                {
                    c.RejectPrincipal();
                    await c.HttpContext.SignOutAsync();
                }
            };
        });
        builder.Services.AddAuthorization();

        var app = builder.Build();

        // Sicherheits-Header, kein Caching der API, einfacher CSRF-Schutz (Pflicht-Header bei Schreibzugriffen)
        app.Use(async (ctx, next) =>
        {
            var hd = ctx.Response.Headers;
            hd["X-Content-Type-Options"] = "nosniff";
            hd["Referrer-Policy"] = "no-referrer";
            hd["X-Frame-Options"] = "DENY";
            hd["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data: blob:; frame-ancestors 'none'";
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                hd["Cache-Control"] = "no-store";
                if (!HttpMethods.IsGet(ctx.Request.Method) && !ctx.Request.Headers.ContainsKey("X-Kiosk"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await ctx.Response.WriteAsJsonAsync(new ErrorResponse("Ungültige Anfrage."));
                    return;
                }
            }
            await next();
        });

        // Startseite mit Versionsnummer an den Skripten ausliefern, damit Browser und Cloudflare
        // nach einem Update sofort die neuen Dateien laden (kein altes app.js aus dem Cache).
        var rootDir = app.Environment.WebRootPath;
        app.Use(async (ctx, next) =>
        {
            var p = ctx.Request.Path.Value;
            var page = p is "/" or "/index.html" ? "index.html" : p is "/tablet" or "/tablet.html" ? "tablet.html" : null;
            if (HttpMethods.IsGet(ctx.Request.Method) && page is not null && rootDir is not null)
            {
                var file = Path.Combine(rootDir, page);
                if (File.Exists(file))
                {
                    var v = Uri.EscapeDataString(VersionInfo.Current);
                    var html = (await File.ReadAllTextAsync(file))
                        .Replace(".js\"", $".js?v={v}\"").Replace(".css\"", $".css?v={v}\"");
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    ctx.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
                    await ctx.Response.WriteAsync(html);
                    return;
                }
            }
            await next();
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            // Skripte/Styles immer beim Server nachfragen (ETag), damit nie eine alte Fassung hängen bleibt
            OnPrepareResponse = c => c.Context.Response.Headers["Cache-Control"] = "no-cache"
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use(async (ctx, next) => await ApiEndpoints.MustChangeGate(ctx, next));
        ApiEndpoints.Map(app);
        AdminEndpoints.Map(app);
        SettingsEndpoints.Map(app);
        DebtEndpoints.Map(app);
        ReportEndpoints.Map(app);
        SupplierEndpoints.Map(app);
        RatingEndpoints.Map(app);
        WishEndpoints.Map(app);
        CommunityEndpoints.Map(app);
        TabletEndpoints.Map(app);

        try
        {
            await app.StartAsync();
        }
        catch (Exception ex)
        {
            await app.DisposeAsync();
            return Result.Fail(IsPortInUse(ex)
                ? $"Port {settings.Port} wird bereits von einem anderen Programm benutzt."
                : $"Der Webserver konnte nicht starten: {ex.Message}");
        }

        _app = app;
        return Result.Success();
    }

    public async Task StopAsync()
    {
        var app = _app;
        if (app is null) return;
        _app = null;
        await app.StopAsync();
        await app.DisposeAsync();
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}

using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record TabletPairRequest(string? Username, string? Password, string? Name);
public record TabletLoginRequest(int UserId, string? Pin);
public record TabletOrderRequest(string? Session, List<CartLine>? Lines);
public record TabletSessionRequest(string? Session);
public record PinRequest(string? Password, string? Pin);

/// <summary>Kurzlebige Anmeldungen am Tablet (nach PIN): 3 Minuten, verlängert sich bei jeder Aktion. Nur im Speicher.</summary>
public sealed class TabletSessions
{
    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(3);
    private readonly ConcurrentDictionary<string, (int UserId, int DeviceId, DateTime Expires)> _s = new();

    public string Start(int userId, int deviceId)
    {
        foreach (var kv in _s.Where(kv => kv.Value.Expires < DateTime.UtcNow || kv.Value.DeviceId == deviceId)) _s.TryRemove(kv.Key, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _s[token] = (userId, deviceId, DateTime.UtcNow + Idle);
        return token;
    }

    public int? UserFor(string? token, int deviceId)
    {
        if (token is null || !_s.TryGetValue(token, out var v)) return null;
        if (v.DeviceId != deviceId || v.Expires < DateTime.UtcNow) { _s.TryRemove(token, out _); return null; }
        _s[token] = v with { Expires = DateTime.UtcNow + Idle };
        return v.UserId;
    }

    public void End(string? token) { if (token is not null) _s.TryRemove(token, out _); }
}

internal static class TabletEndpoints
{
    private const string DeviceKey = "kiosk.tablet";
    private static IResult Fail(string? m, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(m ?? "Das hat leider nicht geklappt."), statusCode: status);
    private static TabletDevice Device(HttpContext ctx) => (TabletDevice)ctx.Items[DeviceKey]!;
    private static string NameOf(User u) => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName;
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "";

    public static void Map(WebApplication app)
    {
        // Einrichten: einmalig mit Admin-Benutzername und -Passwort (Fehlversuche sperren wie beim Login)
        app.MapPost("/api/tablet/pair", async (TabletPairRequest r, UserService users, TabletService tablets) =>
        {
            var auth = await users.AuthenticateAsync(r.Username ?? "", r.Password ?? "");
            if (!auth.Ok) return Fail(auth.Error, StatusCodes.Status401Unauthorized);
            if (auth.Value!.Role != UserRole.Admin) return Fail("Ein Tablet kann nur ein Admin einrichten.", StatusCodes.Status403Forbidden);
            var (d, token) = await tablets.PairAsync(r.Name, auth.Value.Username);
            return Results.Ok(new { token, name = d.Name });
        }).AllowAnonymous();

        // Alles Weitere nur mit gültigem Geräte-Token (Header X-Tablet-Token)
        var t = app.MapGroup("/api/tablet").AllowAnonymous().AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var svc = http.RequestServices.GetRequiredService<TabletService>();
            var device = await svc.ValidateAsync(http.Request.Headers["X-Tablet-Token"].ToString());
            if (device is null) return Fail("Dieses Gerät ist nicht (mehr) als Kiosk-Tablet eingerichtet.", StatusCodes.Status401Unauthorized);
            http.Items[DeviceKey] = device;
            return await next(ctx);
        });

        t.MapGet("/device", (HttpContext ctx) => Results.Ok(new { name = Device(ctx).Name }));

        t.MapGet("/people", async (TabletService svc) =>
            Results.Ok((await svc.PeopleAsync()).Select(u => new
            {
                userId = u.Id, name = NameOf(u), avatarVersion = u.AvatarFile is { Length: >= 8 } f ? f[..8] : null
            })));

        // Profilbilder nur von Personen, die den Tablet-Modus nutzen (PIN gesetzt)
        t.MapGet("/avatar/{id:int}", async (int id, TabletService svc, UserService users, AvatarStore store) =>
        {
            if (!await svc.HasPinAsync(id)) return Results.NotFound();
            var u = await users.GetAsync(id);
            var path = store.PathFor(u?.AvatarFile);
            return path is null || !File.Exists(path) ? Results.NotFound() : Results.Bytes(await File.ReadAllBytesAsync(path), "image/png");
        });

        t.MapPost("/login", async (TabletLoginRequest r, TabletService svc, TabletSessions sessions, DebtService debts, HttpContext ctx) =>
        {
            var d = Device(ctx);
            var res = await svc.VerifyPinAsync(r.UserId, r.Pin, $"Tablet „{d.Name}“");
            if (!res.Ok) return Fail(res.Error, StatusCodes.Status401Unauthorized);
            var acc = await debts.GetAccountAsync(res.Value!.Id);
            return Results.Ok(new { session = sessions.Start(res.Value.Id, d.Id), name = NameOf(res.Value), open = acc?.Balance ?? 0m });
        });

        t.MapGet("/catalog", async (ArticleService articles) =>
        {
            var now = DateTime.UtcNow;
            var cats = await articles.GetCategoriesAsync();
            var list = (await articles.ListAsync(onlyActive: true)).Where(a => a.Stock > 0).Select(a =>
            {
                var price = a.CurrentPrice(now);
                return new { id = a.Id, name = a.Name, categoryId = a.CategoryId, price, regular = a.Price, onSale = price < a.Price, stock = a.Stock };
            }).OrderBy(a => a.name).ToList();
            return Results.Ok(new { categories = cats.Select(c => new { id = c.Id, name = c.Name }), articles = list });
        });

        t.MapPost("/order", async (TabletOrderRequest r, TabletSessions sessions, OrderService orders, DebtService debts, HttpContext ctx) =>
        {
            var userId = sessions.UserFor(r.Session, Device(ctx).Id);
            if (userId is null) return Fail("Die Anmeldung ist abgelaufen. Bitte noch einmal Namen und PIN wählen.", StatusCodes.Status401Unauthorized);
            if (r.Lines is null || r.Lines.Count == 0) return Fail("Der Warenkorb ist leer.");
            var res = await orders.PlaceOrderAsync(userId.Value, r.Lines);
            if (!res.Ok) return Fail(res.Error);
            sessions.End(r.Session);
            var acc = await debts.GetAccountAsync(userId.Value);
            return Results.Ok(new { orderId = res.Value!.Id, total = res.Value.Total, open = acc?.Balance ?? 0m });
        });

        t.MapPost("/logout", (TabletSessionRequest r, TabletSessions sessions) =>
        {
            sessions.End(r.Session);
            return Results.NoContent();
        });

        // ---------- Eigene PIN (angemeldet im normalen Kiosk) ----------
        var me = app.MapGroup("/api/settings").RequireAuthorization();
        me.MapPost("/pin", async (PinRequest r, TabletService svc, HttpContext ctx) =>
        {
            var res = await svc.SetPinAsync(UserId(ctx), r.Password, r.Pin);
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        });
        me.MapPost("/pin/remove", async (TabletService svc, HttpContext ctx) =>
        {
            var res = await svc.RemovePinAsync(UserId(ctx), Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        });

        // ---------- Admin: Geräte und PINs ----------
        var admin = app.MapGroup("/api/admin").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));
        admin.MapGet("/tablets", async (TabletService svc) =>
            Results.Ok((await svc.ListAsync()).Select(d => new
            {
                id = d.Id, name = d.Name, createdBy = d.CreatedBy,
                createdAt = DateTime.SpecifyKind(d.CreatedAt, DateTimeKind.Utc),
                lastSeenAt = d.LastSeenAt is null ? (DateTime?)null : DateTime.SpecifyKind(d.LastSeenAt.Value, DateTimeKind.Utc),
                revoked = d.Revoked
            })));
        admin.MapPost("/tablets/{id:int}/revoke", async (int id, TabletService svc, HttpContext ctx) =>
        {
            var res = await svc.RevokeAsync(id, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        });
        admin.MapPost("/customers/{id:int}/pin/remove", async (int id, TabletService svc, HttpContext ctx) =>
        {
            var res = await svc.RemovePinAsync(id, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        });
    }
}

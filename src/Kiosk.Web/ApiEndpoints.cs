using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kiosk.Web;

public record ErrorResponse(string Error, string? Code = null);
public record LoginRequest(string? Username, string? Password);
public record ChangePasswordRequest(string? OldPassword, string? NewPassword);
public record ProfileDto(int Id, string Username, string DisplayName, string Role, bool MustChangePassword,
    string Theme, bool HasAvatar, string? AvatarVersion, bool IsOwner, bool IsSupplier, bool HasPin = false);
public record CategoryDto(int Id, string Name);
public record RaterDto(int UserId, string Name, string? AvatarVersion, int Stars);
public record ArticleDto(int Id, string Name, int CategoryId, string CategoryName, decimal Price,
    decimal? SalePrice, bool OnSale, int Stock, DateTime? SaleEnd, double? RatingAvg = null, int RatingCount = 0,
    RaterDto? LastRater = null);
public record OrderLineRequest(int ArticleId, int Quantity);
public record OrderRequest(List<OrderLineRequest>? Lines);
public record OrderItemDto(int ArticleId, string Name, int Quantity, decimal RegularPrice, decimal UnitPrice, decimal LineTotal);
public record OrderDto(int Id, DateTime CreatedAt, string Status, decimal Total, decimal DiscountTotal, List<OrderItemDto> Items,
    decimal Paid, string? GiftTo = null, string? GiftMessage = null);

internal static class ApiEndpoints
{
    public const string MustChangeClaim = "mcp";

    private static readonly HashSet<string> AllowedWhileMustChange =
        new(StringComparer.OrdinalIgnoreCase) { "/api/me", "/api/logout", "/api/change-password", "/api/privacy", "/api/version" };

    public static string? ClaimValue(ClaimsPrincipal? p, string type) => p?.FindFirst(type)?.Value;

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    internal static ProfileDto Profile(User u) =>
        new(u.Id, u.Username, u.DisplayName, u.Role.ToString(), u.MustChangePassword,
            u.Theme.ToString().ToLowerInvariant(), u.AvatarFile is not null,
            u.AvatarFile is null ? null : u.AvatarFile[..8],   // nur zum Neuladen im Browser
            u.IsOwner, u.IsSupplier, u.PinHash != null);

    private static IResult Error(string message, int status, string? code = null) =>
        Results.Json(new ErrorResponse(message, code), statusCode: status);

    private static Task SignInAsync(HttpContext ctx, User u)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, u.Id.ToString()),
            new(ClaimTypes.Name, u.Username),
            new(ClaimTypes.Role, u.Role.ToString()),
            new(MustChangeClaim, u.MustChangePassword ? "1" : "0")
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }

    /// <summary>Solange ein Passwortwechsel aussteht, sind nur /me, /logout und /change-password erlaubt.</summary>
    public static async Task MustChangeGate(HttpContext ctx, Func<Task> next)
    {
        if (ctx.User.Identity?.IsAuthenticated == true
            && ClaimValue(ctx.User, MustChangeClaim) == "1"
            && ctx.Request.Path.StartsWithSegments("/api")
            && !AllowedWhileMustChange.Contains(ctx.Request.Path.Value ?? ""))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new ErrorResponse("Bitte lege zuerst ein neues Passwort fest.", "mustChangePassword"));
            return;
        }
        await next();
    }

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapPost("/login", async (LoginRequest req, UserService users, HttpContext ctx) =>
        {
            var r = await users.AuthenticateAsync(req.Username ?? "", req.Password ?? "");
            if (!r.Ok) return Error(r.Error!, StatusCodes.Status401Unauthorized);
            await SignInAsync(ctx, r.Value!);
            return Results.Ok(Profile(r.Value!));
        });

        api.MapPost("/logout", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync();
            return Results.NoContent();
        });

        var secured = api.MapGroup("").RequireAuthorization();

        secured.MapGet("/me", async (HttpContext ctx, UserService users) =>
        {
            var u = await users.GetAsync(int.Parse(ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!));
            return u is null ? Error("Benutzer nicht gefunden.", 401) : Results.Ok(Profile(u));
        });

        secured.MapPost("/change-password", async (ChangePasswordRequest req, HttpContext ctx, UserService users) =>
        {
            var id = int.Parse(ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
            var r = await users.ChangePasswordAsync(id, req.OldPassword ?? "", req.NewPassword ?? "");
            if (!r.Ok) return Error(r.Error!, StatusCodes.Status400BadRequest);
            var u = await users.GetAsync(id);
            await SignInAsync(ctx, u!);   // Cookie mit aktualisiertem Status neu ausstellen
            return Results.Ok(Profile(u!));
        });

        secured.MapGet("/categories", async (ArticleService articles) =>
            Results.Ok((await articles.GetCategoriesAsync()).Select(c => new CategoryDto(c.Id, c.Name))));

        secured.MapGet("/articles", async (ArticleService articles, RatingService ratings, FeatureStore features) =>
        {
            var now = DateTime.UtcNow;
            var list = await articles.ListAsync(onlyActive: true);
            var sums = features.Get().Ratings ? await ratings.GetSummariesAsync() : new Dictionary<int, RatingSummary>();
            return Results.Ok(list.Select(a =>
            {
                var onSale = a.IsOnSale(now);
                return new ArticleDto(a.Id, a.Name, a.CategoryId, a.Category?.Name ?? "", a.Price,
                    onSale ? a.SalePrice : null, onSale, Math.Max(a.Stock, 0),
                    onSale && a.SaleEnd is not null ? Utc(a.SaleEnd.Value) : null,
                    sums.TryGetValue(a.Id, out var rs) ? (double?)rs.Average : null, rs?.Count ?? 0,
                    rs?.Latest is { } l ? RatingEndpoints.Rater(l) : null);
            }));
        });

        secured.MapGet("/orders", async (HttpContext ctx, OrderService orders, DebtService debts, CommunityService community) =>
        {
            var id = int.Parse(ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
            var list = await orders.GetOrdersAsync(userId: id);
            var paid = await debts.GetPaidByOrderAsync(list.Select(o => o.Id));
            var people = list.Any(o => o.GiftToUserId is not null)
                ? (await community.DirectoryAsync()).ToDictionary(u => u.Id, u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName)
                : new Dictionary<int, string>();
            return Results.Ok(list.Select(o => ToDto(o, paid.GetValueOrDefault(o.Id)) with
            {
                GiftTo = o.GiftToUserId is int g ? people.GetValueOrDefault(g, "jemanden") : null,
                GiftMessage = o.GiftMessage
            }));
        });

        secured.MapPost("/orders", async (OrderRequest req, HttpContext ctx, OrderService orders, DebtService debts) =>
        {
            if (req.Lines is null || req.Lines.Count == 0) return Error("Der Warenkorb ist leer.", 400);
            if (req.Lines.Count > 100) return Error("Zu viele Positionen in einer Bestellung.", 400);
            var id = int.Parse(ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
            var r = await orders.PlaceOrderAsync(id, req.Lines.Select(l => new CartLine(l.ArticleId, l.Quantity)));
            if (!r.Ok) return Error(r.Error!, 400);
            var paid = await debts.GetPaidByOrderAsync(new[] { r.Value!.Id });
            return Results.Ok(ToDto(r.Value, paid.GetValueOrDefault(r.Value.Id)));
        });
    }

    private static OrderDto ToDto(Order o, decimal paid) =>
        new(o.Id, Utc(o.CreatedAt), o.Status.ToString(), o.Total, o.DiscountTotal,
            o.Items.Select(i => new OrderItemDto(i.ArticleId, i.ArticleName, i.Quantity, i.RegularPrice, i.UnitPrice, i.LineTotal)).ToList(),
            paid);
}

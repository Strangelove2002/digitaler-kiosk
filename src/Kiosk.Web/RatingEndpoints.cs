using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record RateRequest(int Stars, string? Comment);
public record RatingDto(int Id, int UserId, string Name, string? AvatarVersion, int Stars, string? Comment, DateTime Date, bool IsOwn);
public record PrivacyRequest(string? Text);

/// <summary>Bewertungen, Profilbilder anderer Bewerter und die Datenschutzerklärung.</summary>
internal static class RatingEndpoints
{
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "";
    private static DateTime U(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    private static IResult Fail(string? message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(message ?? "Das hat leider nicht geklappt."), statusCode: status);

    private static string? AvatarVersion(User? u) => u?.AvatarFile is { Length: >= 8 } f ? f[..8] : null;

    internal static string? AvatarOf(User? u) => AvatarVersion(u);

    internal static RaterDto Rater(Rating r) =>
        new(r.UserId, r.User?.DisplayName ?? r.User?.Username ?? "?", AvatarVersion(r.User), r.Stars);

    public static void Map(WebApplication app)
    {
        // ---------- Datenschutz: auch ohne Anmeldung lesbar ----------
        app.MapGet("/api/privacy", (PrivacyStore store) =>
        {
            var (text, isTemplate, updated) = store.Get();
            return Results.Ok(new { text, isTemplate, updatedAt = updated });
        }).AllowAnonymous();

        var g = app.MapGroup("/api").RequireAuthorization();

        g.MapGet("/articles/{id:int}/ratings", async (int id, RatingService svc, HttpContext ctx) =>
        {
            var me = UserId(ctx);
            var list = await svc.GetForArticleAsync(id);
            var bought = (await svc.GetBoughtArticleIdsAsync(me)).Contains(id);
            var own = list.FirstOrDefault(r => r.UserId == me);
            return Results.Ok(new
            {
                average = list.Count == 0 ? (double?)null : Math.Round(list.Average(r => r.Stars), 1),
                count = list.Count,
                canRate = bought,
                own = own is null ? null : new { stars = own.Stars, comment = own.Comment },
                ratings = list.Select(r => new RatingDto(r.Id, r.UserId, r.User?.DisplayName ?? r.User?.Username ?? "?",
                    AvatarVersion(r.User), r.Stars, r.Comment, U(r.UpdatedAt), r.UserId == me)).ToList()
            });
        }).RequireFeature(f => f.Ratings);

        g.MapPost("/articles/{id:int}/rating", async (int id, RateRequest r, RatingService svc, HttpContext ctx) =>
        {
            var res = await svc.RateAsync(UserId(ctx), id, r.Stars, r.Comment);
            return res.Ok ? Results.Ok(new { stars = res.Value!.Stars }) : Fail(res.Error);
        }).RequireFeature(f => f.Ratings);

        g.MapPost("/articles/{id:int}/rating/remove", async (int id, RatingService svc, HttpContext ctx) =>
        {
            var res = await svc.DeleteOwnAsync(UserId(ctx), id);
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        }).RequireFeature(f => f.Ratings);

        // Welche Artikel darf ich bewerten, welche habe ich schon bewertet? (für „Meine Bestellungen“)
        g.MapGet("/ratings/mine", async (RatingService svc, HttpContext ctx) =>
        {
            var me = UserId(ctx);
            var bought = await svc.GetBoughtArticleIdsAsync(me);
            var own = await svc.GetOwnAsync(me);
            return Results.Ok(new { ratable = bought.Order().ToList(), own = own.ToDictionary(k => k.Key.ToString(), v => v.Value.Stars) });
        }).RequireFeature(f => f.Ratings);

        // Profilbild eines anderen Nutzers – nur wenn er bewertet oder sich etwas gewünscht hat (sonst privat) oder man Admin ist
        g.MapGet("/users/{id:int}/avatar", async (int id, UserService users, CommunityService community,
            AvatarStore store, HttpContext ctx) =>
        {
            var isAdmin = ctx.User.IsInRole(nameof(UserRole.Admin));
            if (id != UserId(ctx) && !isAdmin && !await community.IsVisibleAsync(id))
                return Results.NotFound();
            var u = await users.GetAsync(id);
            var path = store.PathFor(u?.AvatarFile);
            if (path is null || !File.Exists(path)) return Results.NotFound();
            return Results.Bytes(await File.ReadAllBytesAsync(path), "image/png");
        });

        // ---------- Admin ----------
        var admin = app.MapGroup("/api/admin").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        admin.MapPost("/ratings/{id:int}/delete", async (int id, RatingService svc, HttpContext ctx) =>
        {
            var res = await svc.DeleteAsync(id, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        }).RequireFeature(f => f.Ratings);

        // Datenschutzerklärung bearbeiten darf nur der Inhaber
        admin.MapPost("/privacy", async (PrivacyRequest r, PrivacyStore store, UserService users, HttpContext ctx) =>
        {
            var u = await users.GetAsync(UserId(ctx));
            if (u is not { IsOwner: true }) return Fail("Nur der Inhaber kann die Datenschutzerklärung ändern.", StatusCodes.Status403Forbidden);
            var text = (r.Text ?? "").Trim();
            if (text.Length < 20) return Fail("Die Datenschutzerklärung ist zu kurz.");
            if (text.Length > PrivacyStore.MaxLength) return Fail("Die Datenschutzerklärung ist zu lang.");
            store.Save(text);
            return Results.Ok(new { saved = true });
        });

        admin.MapPost("/privacy/reset", async (PrivacyStore store, UserService users, HttpContext ctx) =>
        {
            var u = await users.GetAsync(UserId(ctx));
            if (u is not { IsOwner: true }) return Fail("Nur der Inhaber kann die Datenschutzerklärung ändern.", StatusCodes.Status403Forbidden);
            store.Reset();
            return Results.Ok(new { reset = true });
        });
    }
}

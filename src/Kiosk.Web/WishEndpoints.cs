using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record WishRequest(string? Name, string? Note);
public record WishDto(int Id, string Name, string? Note, DateTime CreatedAt, int UserId, string UserName, string? AvatarVersion,
    int Likes, bool LikedByMe, bool IsMine, bool IsDone, DateTime? DoneAt);

/// <summary>Wunschliste: alle angemeldeten Nutzer sehen, wünschen und liken; Admins markieren als erfüllt.</summary>
internal static class WishEndpoints
{
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "";
    private static DateTime U(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static IResult Fail(string? m, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(m ?? "Das hat leider nicht geklappt."), statusCode: status);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/wishes").RequireAuthorization().RequireFeature(f => f.Wishes);

        g.MapGet("", async (WishService svc, HttpContext ctx) =>
        {
            var me = UserId(ctx);
            return Results.Ok((await svc.ListAsync(me)).Select(v => new WishDto(v.Wish.Id, v.Wish.Name, v.Wish.Note, U(v.Wish.CreatedAt),
                v.Wish.UserId, v.Wish.User?.DisplayName ?? v.Wish.User?.Username ?? "?", RatingEndpoints.AvatarOf(v.Wish.User),
                v.Likes, v.LikedByMe, v.Wish.UserId == me, v.Wish.IsDone, v.Wish.DoneAt is null ? null : U(v.Wish.DoneAt.Value))).ToList());
        });

        g.MapPost("", async (WishRequest r, WishService svc, HttpContext ctx) =>
        {
            var res = await svc.CreateAsync(UserId(ctx), r.Name, r.Note);
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        });

        g.MapPost("/{id:int}/like", async (int id, FlagRequest r, WishService svc, HttpContext ctx) =>
        {
            var res = await svc.LikeAsync(UserId(ctx), id, r.Value);
            return res.Ok ? Results.Ok(new { likes = res.Value }) : Fail(res.Error);
        });

        g.MapPost("/{id:int}/delete", async (int id, WishService svc, HttpContext ctx) =>
        {
            var res = await svc.DeleteAsync(UserId(ctx), ctx.User.IsInRole(nameof(UserRole.Admin)), id, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error, StatusCodes.Status403Forbidden);
        });

        var admin = app.MapGroup("/api/admin/wishes").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin))).RequireFeature(f => f.Wishes);
        admin.MapPost("/{id:int}/done", async (int id, FlagRequest r, WishService svc, HttpContext ctx) =>
        {
            var res = await svc.SetDoneAsync(id, r.Value, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        });
    }
}

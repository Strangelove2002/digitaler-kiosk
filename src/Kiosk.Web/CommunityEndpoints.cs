using System.Security.Claims;
using Kiosk.Core;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record GiftRequest(int ToUserId, int ArticleId, int Quantity, string? Message, bool ShowPublic);
public record ProfileSettingsRequest(int? BirthMonth, int? BirthDay, bool PublicProfile, int? FavoriteArticleId);
public record GoalRequest(string? Title, string? Reward, int Target, int? CategoryId, DateTime Start, DateTime End);
public record PollRequest(string? Question, List<string?>? Options);
public record VoteRequest(int OptionId);
public record PostRequest(string? Text);
public record ReactRequest(string? Emoji, bool Value);
public record PongRequest(int Points, int CpuPoints);
public record PersonDto(int UserId, string Name, string? AvatarVersion);

/// <summary>Social Hub: Einen ausgeben, Nachrichten, Neuigkeiten, Geburtstage, Ziele, Umfragen, Pinnwand, Pong, Profile.</summary>
internal static class CommunityEndpoints
{
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "";
    private static bool IsAdmin(HttpContext ctx) => ctx.User.IsInRole(nameof(UserRole.Admin));
    private static DateTime U(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static IResult Fail(string? m, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(m ?? "Das hat leider nicht geklappt."), statusCode: status);
    private static string NameOf(User u) => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName;
    private static string? Av(string? file) => file is { Length: >= 8 } f ? f[..8] : null;

    private static object GoalDto(GoalProgress g) => new
    {
        id = g.Goal.Id, title = g.Goal.Title, reward = g.Goal.Reward, target = g.Goal.Target, progress = g.Progress,
        category = g.CategoryName, start = U(g.Goal.StartAt), end = U(g.Goal.EndAt),
        reached = g.Goal.ReachedAt is not null, ended = g.Goal.EndAt <= DateTime.UtcNow
    };

    private static bool Flag(Features f, string key) => key switch
    {
        "ratings" => f.Ratings, "wishes" => f.Wishes, "gifts" => f.Gifts, "birthdays" => f.Birthdays, "goals" => f.Goals,
        "polls" => f.Polls, "board" => f.Board, "pongBoard" => f.PongBoard, "news" => f.News, "profiles" => f.Profiles, _ => true
    };

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api").RequireAuthorization();
        var admin = app.MapGroup("/api/admin/community").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // ---------- Einen ausgeben ----------
        g.MapGet("/people", async (CommunityService svc, HttpContext ctx) =>
        {
            var me = UserId(ctx);
            return Results.Ok((await svc.DirectoryAsync()).Where(u => u.Id != me)
                .Select(u => new PersonDto(u.Id, NameOf(u), null)).ToList());
        }).RequireFeature(f => f.Gifts);

        g.MapPost("/gifts", async (GiftRequest r, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.GiveAsync(UserId(ctx), r.ToUserId, r.ArticleId, r.Quantity, r.Message, r.ShowPublic);
            return res.Ok ? Results.Ok(new { orderId = res.Value!.Id, total = res.Value.Total }) : Fail(res.Error);
        }).RequireFeature(f => f.Gifts);

        // ---------- Nachrichten (Glocke) ----------
        g.MapGet("/notifications", async (CommunityService svc, HttpContext ctx) =>
            Results.Ok((await svc.GetNotificationsAsync(UserId(ctx)))
                .Select(n => new { id = n.Id, kind = n.Kind, text = n.Text, createdAt = U(n.CreatedAt), read = n.ReadAt is not null })));
        g.MapGet("/notifications/count", async (CommunityService svc, HttpContext ctx) =>
            Results.Ok(new { unread = await svc.CountUnreadAsync(UserId(ctx)) }));
        g.MapPost("/notifications/read", async (CommunityService svc, HttpContext ctx) =>
        {
            await svc.MarkAllReadAsync(UserId(ctx));
            return Results.NoContent();
        });

        // ---------- Startseite/Social Hub: Neuigkeiten, Geburtstage, Ziele ----------
        g.MapGet("/community", async (CommunityService svc, FeatureStore features) =>
        {
            var f = features.Get();
            var today = KioskTime.ToLocal(DateTime.UtcNow).Date;
            var birthdays = f.Birthdays ? await svc.BirthdaysTodayAsync(today) : new List<BirthdayPerson>();
            var goals = f.Goals ? await svc.GetGoalsAsync() : new List<GoalProgress>();
            var acts = f.News ? (await svc.GetActivitiesAsync(80)).Where(a => FeatureGate.ActivityVisible(f, a.Kind)).Take(40).ToList()
                : new List<Activity>();
            return Results.Ok(new
            {
                birthdays = birthdays.Select(b => new PersonDto(b.UserId, b.Name, Av(b.AvatarFile))).ToList(),
                goals = goals.Select(GoalDto).ToList(),
                activities = acts.Select(a => new { id = a.Id, kind = a.Kind, text = a.Text, userId = a.UserId, createdAt = U(a.CreatedAt) }).ToList()
            });
        });

        // ---------- Umfragen ----------
        g.MapGet("/polls", async (CommunityService svc, HttpContext ctx) =>
            Results.Ok((await svc.GetPollsAsync(UserId(ctx))).Select(p => new
            {
                id = p.Poll.Id, question = p.Poll.Question, closed = p.Poll.IsClosed, createdAt = U(p.Poll.CreatedAt),
                total = p.Total, myOptionId = p.MyOptionId,
                options = p.Poll.Options.Select(o => new { id = o.Id, text = o.Text, votes = p.Votes.GetValueOrDefault(o.Id) })
            }))).RequireFeature(f => f.Polls);
        g.MapPost("/polls/{id:int}/vote", async (int id, VoteRequest r, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.VoteAsync(UserId(ctx), id, r.OptionId);
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        }).RequireFeature(f => f.Polls);

        // ---------- Pinnwand ----------
        g.MapGet("/posts", async (CommunityService svc, HttpContext ctx) =>
        {
            var me = UserId(ctx);
            return Results.Ok((await svc.GetPostsAsync(me)).Select(p => new
            {
                id = p.Post.Id, text = p.Post.Text, createdAt = U(p.Post.CreatedAt), userId = p.Post.UserId,
                name = p.Post.User is null ? "?" : NameOf(p.Post.User), avatarVersion = Av(p.Post.User?.AvatarFile),
                isMine = p.Post.UserId == me,
                reactions = CommunityService.Emojis.Select(e => new { emoji = e, count = p.Reactions.GetValueOrDefault(e), mine = p.Mine.Contains(e) })
            }));
        }).RequireFeature(f => f.Board);
        g.MapPost("/posts", async (PostRequest r, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.CreatePostAsync(UserId(ctx), r.Text);
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        }).RequireFeature(f => f.Board);
        g.MapPost("/posts/{id:int}/delete", async (int id, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.DeletePostAsync(UserId(ctx), IsAdmin(ctx), id, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error, StatusCodes.Status403Forbidden);
        }).RequireFeature(f => f.Board);
        g.MapPost("/posts/{id:int}/react", async (int id, ReactRequest r, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.ReactAsync(UserId(ctx), id, r.Emoji ?? "", r.Value);
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        }).RequireFeature(f => f.Board);

        // ---------- Pong ----------
        g.MapGet("/pong/leaderboard", async (CommunityService svc) =>
            Results.Ok((await svc.PongLeaderboardAsync()).Select(e => new
            {
                userId = e.UserId, name = e.Name, avatarVersion = Av(e.AvatarFile), wins = e.Wins, games = e.Games, bestMargin = e.BestMargin
            }))).RequireFeature(f => f.PongBoard);
        g.MapPost("/pong/results", async (PongRequest r, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.AddPongResultAsync(UserId(ctx), r.Points, r.CpuPoints);
            return res.Ok ? Results.Ok(new { saved = true }) : Fail(res.Error);
        }).RequireFeature(f => f.PongBoard);

        // ---------- Profil ----------
        g.MapGet("/users/{id:int}/profile", async (int id, CommunityService svc, FeatureStore features, HttpContext ctx) =>
        {
            var self = id == UserId(ctx);
            if (!self && !features.Get().Profiles) return FeatureGate.Off();
            var p = await svc.GetProfileAsync(id, self);
            if (p is null) return Fail("Nicht gefunden.", StatusCodes.Status404NotFound);
            var visible = self || IsAdmin(ctx) || await svc.IsVisibleAsync(id);
            return Results.Ok(new
            {
                userId = id, name = NameOf(p.User), avatarVersion = visible ? Av(p.User.AvatarFile) : null,
                isSelf = self, isPublic = p.User.PublicProfile,
                // Wer seinen Geburtstag einträgt, möchte, dass er angezeigt wird (Hinweis in den Einstellungen)
                birthday = p.User.BirthMonth is int m && p.User.BirthDay is int d ? $"{d:00}.{m:00}." : null,
                favorite = p.FavoriteArticle,
                badges = p.Badges.Select(b => new { key = b.Key, icon = b.Icon, title = b.Title, description = b.Description }),
                ratings = p.Ratings.Select(x => new { article = x.Article, stars = x.Rating.Stars, comment = x.Rating.Comment, date = U(x.Rating.UpdatedAt) }),
                openWishes = p.OpenWishes,
                settings = self ? new { birthMonth = p.User.BirthMonth, birthDay = p.User.BirthDay, favoriteArticleId = p.User.FavoriteArticleId } : null
            });
        });
        g.MapPost("/settings/profile", async (ProfileSettingsRequest r, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.SetProfileAsync(UserId(ctx), r.BirthMonth, r.BirthDay, r.PublicProfile, r.FavoriteArticleId);
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        });

        // ---------- Schalter für Social-Funktionen ----------
        g.MapGet("/features", (FeatureStore store) => Results.Ok(store.Get()));
        app.MapGet("/api/admin/features", (FeatureStore store) => Results.Ok(new
        {
            values = store.Get(),
            catalog = Features.Catalog.Select(c => new { key = c.Key, title = c.Title, description = c.Description })
        })).RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));
        app.MapPost("/api/admin/features", async (Features f, FeatureStore store, HttpContext ctx, AuditService audit) =>
        {
            var old = store.Get();
            store.Save(f);
            var changed = Features.Catalog.Select(c => c.Key)
                .Where(k => Flag(old, k) != Flag(f, k)).Select(k => $"{k}: {(Flag(f, k) ? "an" : "aus")}").ToList();
            if (changed.Count > 0) await audit.WriteAsync(Actor(ctx), "Social-Funktionen geändert", string.Join(", ", changed));
            return Results.Ok(store.Get());
        }).RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // ---------- Admin ----------
        admin.MapPost("/goals", async (GoalRequest r, CommunityService svc, HttpContext ctx) =>
        {
            // Datum aus dem Formular ist Ortszeit (Start 0:00, Ende einschließlich des Tages)
            var start = KioskTime.ToUtc(DateTime.SpecifyKind(r.Start.Date, DateTimeKind.Unspecified));
            var end = KioskTime.ToUtc(DateTime.SpecifyKind(r.End.Date.AddDays(1), DateTimeKind.Unspecified));
            var res = await svc.CreateGoalAsync(r.Title, r.Reward, r.Target, r.CategoryId, start, end, Actor(ctx));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        }).RequireFeature(f => f.Goals);
        admin.MapPost("/goals/{id:int}/delete", async (int id, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.DeleteGoalAsync(id, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        }).RequireFeature(f => f.Goals);
        admin.MapPost("/polls", async (PollRequest r, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.CreatePollAsync(r.Question, r.Options ?? new List<string?>(), Actor(ctx));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        }).RequireFeature(f => f.Polls);
        admin.MapPost("/polls/{id:int}/close", async (int id, FlagRequest r, CommunityService svc) =>
        {
            var res = await svc.SetPollClosedAsync(id, r.Value);
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        }).RequireFeature(f => f.Polls);
        admin.MapPost("/polls/{id:int}/delete", async (int id, CommunityService svc, HttpContext ctx) =>
        {
            var res = await svc.DeletePollAsync(id, Actor(ctx));
            return res.Ok ? Results.NoContent() : Fail(res.Error);
        }).RequireFeature(f => f.Polls);
    }
}

using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public record Badge(string Key, string Icon, string Title, string Description);
public record BirthdayPerson(int UserId, string Name, string? AvatarFile);
public record GoalProgress(CommunityGoal Goal, int Progress, string? CategoryName);
public record PollView(Poll Poll, Dictionary<int, int> Votes, int? MyOptionId, int Total);
public record PostView(Post Post, Dictionary<string, int> Reactions, HashSet<string> Mine);
public record PongEntry(int UserId, string Name, string? AvatarFile, int Wins, int Games, int BestMargin);
public record ProfileView(User User, List<Badge> Badges, string? FavoriteArticle, List<(Rating Rating, string Article)> Ratings,
    int OpenWishes);

/// <summary>
/// „Treffpunkt“: Geschenke, Nachrichten, Neuigkeiten, Geburtstage, Gemeinschaftsziele, Umfragen, Pinnwand,
/// Pong-Bestenliste, Abzeichen und Profile. Käufe werden nie ohne ausdrückliche Zustimmung öffentlich gezeigt.
/// </summary>
public class CommunityService
{
    public static readonly string[] Emojis = { "👍", "❤️", "😂", "🎉", "😮" };
    private readonly IDbContextFactory<KioskDbContext> _factory;
    private readonly OrderService _orders;

    public CommunityService(IDbContextFactory<KioskDbContext> factory, OrderService orders)
    {
        _factory = factory;
        _orders = orders;
    }

    private static string NameOf(User? u) => string.IsNullOrWhiteSpace(u?.DisplayName) ? u?.Username ?? "?" : u!.DisplayName;

    // ================= Einen ausgeben =================
    public async Task<Result<Order>> GiveAsync(int fromUserId, int toUserId, int articleId, int quantity, string? message, bool showPublic)
    {
        if (fromUserId == toUserId) return Result<Order>.Fail("Dir selbst kannst du nichts ausgeben – einfach normal kaufen. 😉");
        if (quantity is < 1 or > 10) return Result<Order>.Fail("Bitte 1 bis 10 Stück wählen.");
        message = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        if (message is { Length: > 200 }) return Result<Order>.Fail("Die Nachricht darf höchstens 200 Zeichen lang sein.");
        await using (var db = _factory.CreateDbContext())
        {
            var to = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == toUserId);
            if (to is null || to.IsLocked) return Result<Order>.Fail("Diese Person gibt es nicht (mehr).");
        }
        var placed = await _orders.PlaceOrderAsync(fromUserId, new[] { new CartLine(articleId, quantity) });
        if (!placed.Ok) return placed;

        await using var db2 = _factory.CreateDbContext();
        var order = await db2.Orders.Include(o => o.Items).FirstAsync(o => o.Id == placed.Value!.Id);
        order.GiftToUserId = toUserId;
        order.GiftMessage = message;
        var from = await db2.Users.FirstAsync(u => u.Id == fromUserId);
        var toUser = await db2.Users.FirstAsync(u => u.Id == toUserId);
        var item = order.Items[0];
        var what = $"{(quantity == 1 ? "ein" : quantity.ToString())} {item.ArticleName}";
        CommunityLog.Notify(db2, toUserId, "gift",
            $"🎁 {NameOf(from)} gibt dir {what} aus!{(message is null ? "" : $" „{message}“")} Hol es dir einfach am Kiosk ab.");
        if (showPublic)
            CommunityLog.Activity(db2, "gift", $"🎁 {NameOf(from)} hat {NameOf(toUser)} {what} ausgegeben.", fromUserId, item.ArticleId);
        await db2.SaveChangesAsync();
        return Result<Order>.Success(order);
    }

    /// <summary>Aktive Kolleg:innen für „Einen ausgeben“ (Name und Bild, nichts weiter).</summary>
    public async Task<List<User>> DirectoryAsync()
    {
        await using var db = _factory.CreateDbContext();
        return await db.Users.AsNoTracking().Where(u => !u.IsLocked).OrderBy(u => u.DisplayName).ThenBy(u => u.Username).ToListAsync();
    }

    // ================= Nachrichten =================
    public async Task<List<Notification>> GetNotificationsAsync(int userId, int take = 30)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Notifications.AsNoTracking().Where(n => n.UserId == userId)
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(take).ToListAsync();
    }

    public async Task<int> CountUnreadAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Notifications.CountAsync(n => n.UserId == userId && n.ReadAt == null);
    }

    public async Task MarkAllReadAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        var now = DateTime.UtcNow;
        await db.Notifications.Where(n => n.UserId == userId && n.ReadAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now));
    }

    // ================= Neuigkeiten =================
    public async Task<List<Activity>> GetActivitiesAsync(int take = 40)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Activities.AsNoTracking().OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).Take(take).ToListAsync();
    }

    // ================= Geburtstage =================
    public async Task<List<BirthdayPerson>> BirthdaysTodayAsync(DateTime localToday)
    {
        await using var db = _factory.CreateDbContext();
        var list = await db.Users.AsNoTracking()
            .Where(u => !u.IsLocked && u.BirthMonth == localToday.Month && u.BirthDay == localToday.Day).ToListAsync();
        // 29. Februar: in Nicht-Schaltjahren am 28. feiern
        if (localToday is { Month: 2, Day: 28 } && !DateTime.IsLeapYear(localToday.Year))
            list.AddRange(await db.Users.AsNoTracking().Where(u => !u.IsLocked && u.BirthMonth == 2 && u.BirthDay == 29).ToListAsync());
        return list.Select(u => new BirthdayPerson(u.Id, NameOf(u), u.AvatarFile)).ToList();
    }

    public async Task<Result> SetProfileAsync(int userId, int? birthMonth, int? birthDay, bool publicProfile, int? favoriteArticleId)
    {
        if ((birthMonth is null) != (birthDay is null)) return Result.Fail("Bitte Tag und Monat angeben – oder beides leer lassen.");
        if (birthMonth is not null)
        {
            if (birthMonth is < 1 or > 12) return Result.Fail("Ungültiger Monat.");
            if (birthDay < 1 || birthDay > DateTime.DaysInMonth(2024, birthMonth.Value)) return Result.Fail("Ungültiger Tag.");
        }
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        if (favoriteArticleId is not null && !await db.Articles.AnyAsync(a => a.Id == favoriteArticleId && a.IsActive))
            return Result.Fail("Dieser Artikel ist nicht verfügbar.");
        u.BirthMonth = birthMonth; u.BirthDay = birthDay; u.PublicProfile = publicProfile; u.FavoriteArticleId = favoriteArticleId;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    // ================= Gemeinschaftsziel =================
    public async Task<Result<CommunityGoal>> CreateGoalAsync(string? title, string? reward, int target, int? categoryId,
        DateTime startUtc, DateTime endUtc, string actor)
    {
        title = (title ?? "").Trim(); reward = (reward ?? "").Trim();
        if (title.Length is < 3 or > 100) return Result<CommunityGoal>.Fail("Bitte einen Titel (3–100 Zeichen) angeben.");
        if (reward.Length is < 2 or > 200) return Result<CommunityGoal>.Fail("Bitte die Belohnung angeben (bis 200 Zeichen).");
        if (target is < 1 or > 1_000_000) return Result<CommunityGoal>.Fail("Bitte ein Ziel größer 0 angeben.");
        if (endUtc <= startUtc) return Result<CommunityGoal>.Fail("Das Ende muss nach dem Start liegen.");
        await using var db = _factory.CreateDbContext();
        if (categoryId is not null && !await db.Categories.AnyAsync(c => c.Id == categoryId))
            return Result<CommunityGoal>.Fail("Kategorie nicht gefunden.");
        var g = new CommunityGoal { Title = title, Reward = reward, Target = target, CategoryId = categoryId,
            StartAt = startUtc, EndAt = endUtc, CreatedBy = actor };
        db.Goals.Add(g);
        CommunityLog.Activity(db, "goal", $"🎯 Neues Gemeinschaftsziel: {title} – Belohnung: {reward}");
        Audit.Add(db, actor, "Gemeinschaftsziel angelegt", null, quantity: target, details: $"{title} → {reward}");
        await db.SaveChangesAsync();
        return Result<CommunityGoal>.Success(g);
    }

    public async Task<Result> DeleteGoalAsync(int id, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var g = await db.Goals.FirstOrDefaultAsync(x => x.Id == id);
        if (g is null) return Result.Fail("Ziel nicht gefunden.");
        db.Goals.Remove(g);
        Audit.Add(db, actor, "Gemeinschaftsziel gelöscht", null, details: g.Title);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Laufende und kürzlich beendete Ziele mit Fortschritt. Erreicht ein Ziel zum ersten Mal sein Soll,
    /// gibt es eine Neuigkeit und eine Nachricht an alle.</summary>
    public async Task<List<GoalProgress>> GetGoalsAsync(DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        await using var db = _factory.CreateDbContext();
        var goals = await db.Goals.Where(g => g.EndAt > now.AddDays(-7)).OrderBy(g => g.EndAt).ToListAsync();
        var cats = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);
        var result = new List<GoalProgress>();
        var changed = false;
        foreach (var g in goals)
        {
            var q = db.OrderItems.Where(i => db.Orders.Any(o => o.Id == i.OrderId && o.Status != OrderStatus.Storniert
                && o.CreatedAt >= g.StartAt && o.CreatedAt < g.EndAt));
            if (g.CategoryId is not null) q = q.Where(i => db.Articles.Any(a => a.Id == i.ArticleId && a.CategoryId == g.CategoryId));
            var progress = await q.SumAsync(i => (int?)i.Quantity) ?? 0;
            if (progress >= g.Target && g.ReachedAt is null && now < g.EndAt.AddDays(1))
            {
                g.ReachedAt = now;
                CommunityLog.Activity(db, "goal", $"🎉 Gemeinschaftsziel erreicht: {g.Title}! Belohnung: {g.Reward}");
                foreach (var uid in await db.Users.Where(u => !u.IsLocked).Select(u => u.Id).ToListAsync())
                    CommunityLog.Notify(db, uid, "goal", $"🎉 Geschafft! Das Gemeinschaftsziel „{g.Title}“ ist erreicht: {g.Reward}");
                changed = true;
            }
            result.Add(new GoalProgress(g, progress, g.CategoryId is int cid && cats.TryGetValue(cid, out var n) ? n : null));
        }
        if (changed) await db.SaveChangesAsync();
        return result;
    }

    // ================= Umfragen =================
    public async Task<Result<Poll>> CreatePollAsync(string? question, IEnumerable<string?> options, string actor)
    {
        question = (question ?? "").Trim();
        var opts = options.Select(o => (o ?? "").Trim()).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (question.Length is < 3 or > 200) return Result<Poll>.Fail("Bitte eine Frage (3–200 Zeichen) eingeben.");
        if (opts.Count is < 2 or > 8) return Result<Poll>.Fail("Bitte 2 bis 8 verschiedene Antworten angeben.");
        if (opts.Any(o => o.Length > 100)) return Result<Poll>.Fail("Eine Antwort darf höchstens 100 Zeichen lang sein.");
        await using var db = _factory.CreateDbContext();
        var p = new Poll { Question = question, CreatedBy = actor };
        for (var i = 0; i < opts.Count; i++) p.Options.Add(new PollOption { Text = opts[i], Sort = i });
        db.Polls.Add(p);
        CommunityLog.Activity(db, "poll", $"🗳️ Neue Umfrage: {question}");
        await db.SaveChangesAsync();
        return Result<Poll>.Success(p);
    }

    public async Task<Result> VoteAsync(int userId, int pollId, int optionId)
    {
        await using var db = _factory.CreateDbContext();
        var p = await db.Polls.Include(x => x.Options).FirstOrDefaultAsync(x => x.Id == pollId);
        if (p is null) return Result.Fail("Umfrage nicht gefunden.");
        if (p.IsClosed) return Result.Fail("Die Umfrage ist beendet.");
        if (p.Options.All(o => o.Id != optionId)) return Result.Fail("Ungültige Antwort.");
        var v = await db.PollVotes.FirstOrDefaultAsync(x => x.PollId == pollId && x.UserId == userId);
        if (v is null) db.PollVotes.Add(new PollVote { PollId = pollId, UserId = userId, OptionId = optionId });
        else { v.OptionId = optionId; v.CreatedAt = DateTime.UtcNow; }
        try { await db.SaveChangesAsync(); } catch (DbUpdateException) { return Result.Fail("Bitte noch einmal versuchen."); }
        return Result.Success();
    }

    public async Task<Result> SetPollClosedAsync(int pollId, bool closed)
    {
        await using var db = _factory.CreateDbContext();
        var n = await db.Polls.Where(p => p.Id == pollId).ExecuteUpdateAsync(u => u.SetProperty(p => p.IsClosed, closed));
        return n > 0 ? Result.Success() : Result.Fail("Umfrage nicht gefunden.");
    }

    public async Task<Result> DeletePollAsync(int pollId, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var p = await db.Polls.FirstOrDefaultAsync(x => x.Id == pollId);
        if (p is null) return Result.Fail("Umfrage nicht gefunden.");
        db.Polls.Remove(p);
        Audit.Add(db, actor, "Umfrage gelöscht", null, details: p.Question);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Umfragen (offene zuerst). Wer wie abgestimmt hat, bleibt geheim – nur Summen.</summary>
    public async Task<List<PollView>> GetPollsAsync(int me, int take = 20)
    {
        await using var db = _factory.CreateDbContext();
        var polls = await db.Polls.AsNoTracking().Include(p => p.Options)
            .OrderBy(p => p.IsClosed).ThenByDescending(p => p.CreatedAt).Take(take).ToListAsync();
        var ids = polls.Select(p => p.Id).ToList();
        var votes = await db.PollVotes.AsNoTracking().Where(v => ids.Contains(v.PollId)).ToListAsync();
        return polls.Select(p =>
        {
            p.Options = p.Options.OrderBy(o => o.Sort).ToList();
            var pv = votes.Where(v => v.PollId == p.Id).ToList();
            return new PollView(p, pv.GroupBy(v => v.OptionId).ToDictionary(g => g.Key, g => g.Count()),
                pv.FirstOrDefault(v => v.UserId == me)?.OptionId, pv.Count);
        }).ToList();
    }

    // ================= Pinnwand =================
    public async Task<Result<Post>> CreatePostAsync(int userId, string? text)
    {
        text = (text ?? "").Trim();
        if (text.Length < 2) return Result<Post>.Fail("Schreib etwas mehr. 🙂");
        if (text.Length > 280) return Result<Post>.Fail("Höchstens 280 Zeichen.");
        await using var db = _factory.CreateDbContext();
        var since = DateTime.UtcNow.AddMinutes(-1);
        if (await db.Posts.CountAsync(p => p.UserId == userId && p.CreatedAt > since) >= 3)
            return Result<Post>.Fail("Nicht so schnell – warte kurz, bevor du wieder etwas postest.");
        var p = new Post { UserId = userId, Text = text };
        db.Posts.Add(p);
        await db.SaveChangesAsync();
        return Result<Post>.Success(p);
    }

    public async Task<Result> DeletePostAsync(int userId, bool isAdmin, int postId, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var p = await db.Posts.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == postId);
        if (p is null) return Result.Fail("Beitrag nicht gefunden.");
        if (p.UserId != userId && !isAdmin) return Result.Fail("Du kannst nur deine eigenen Beiträge löschen.");
        db.Posts.Remove(p);
        if (p.UserId != userId) Audit.Add(db, actor, "Pinnwand-Beitrag gelöscht", null, details: $"von {p.User?.Username}: „{p.Text}“");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> ReactAsync(int userId, int postId, string emoji, bool on)
    {
        if (!Emojis.Contains(emoji)) return Result.Fail("Diese Reaktion gibt es nicht.");
        await using var db = _factory.CreateDbContext();
        if (!await db.Posts.AnyAsync(p => p.Id == postId)) return Result.Fail("Beitrag nicht gefunden.");
        var r = await db.PostReactions.FirstOrDefaultAsync(x => x.PostId == postId && x.UserId == userId && x.Emoji == emoji);
        if (on && r is null) db.PostReactions.Add(new PostReaction { PostId = postId, UserId = userId, Emoji = emoji });
        if (!on && r is not null) db.PostReactions.Remove(r);
        try { await db.SaveChangesAsync(); } catch (DbUpdateException) { /* doppelt geklickt */ }
        return Result.Success();
    }

    public async Task<List<PostView>> GetPostsAsync(int me, int take = 50)
    {
        await using var db = _factory.CreateDbContext();
        var posts = await db.Posts.AsNoTracking().Include(p => p.User).Include(p => p.Reactions)
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(take).ToListAsync();
        return posts.Select(p => new PostView(p,
            p.Reactions.GroupBy(r => r.Emoji).ToDictionary(g => g.Key, g => g.Count()),
            p.Reactions.Where(r => r.UserId == me).Select(r => r.Emoji).ToHashSet())).ToList();
    }

    // ================= Pong =================
    public async Task<Result<PongResult>> AddPongResultAsync(int userId, int points, int cpuPoints)
    {
        // Ein Spiel geht bis 7 – alles andere kann kein echtes Ergebnis sein
        if (points is < 0 or > 7 || cpuPoints is < 0 or > 7 || (points != 7) == (cpuPoints != 7))
            return Result<PongResult>.Fail("Ungültiges Ergebnis.");
        await using var db = _factory.CreateDbContext();
        var since = DateTime.UtcNow.AddSeconds(-20);
        if (await db.PongResults.AnyAsync(r => r.UserId == userId && r.CreatedAt > since))
            return Result<PongResult>.Fail("So schnell spielt niemand Pong. 😄");
        var r = new PongResult { UserId = userId, Points = points, CpuPoints = cpuPoints };
        db.PongResults.Add(r);
        if (points == 7 && cpuPoints == 0)
        {
            var u = await db.Users.FirstAsync(x => x.Id == userId);
            CommunityLog.Activity(db, "pong", $"🏓 {NameOf(u)} hat den Computer 7:0 geschlagen!", userId);
        }
        await db.SaveChangesAsync();
        return Result<PongResult>.Success(r);
    }

    public async Task<List<PongEntry>> PongLeaderboardAsync(int take = 10)
    {
        await using var db = _factory.CreateDbContext();
        var all = await db.PongResults.AsNoTracking().ToListAsync();
        var users = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id);
        return all.GroupBy(r => r.UserId).Where(g => users.ContainsKey(g.Key))
            .Select(g => new PongEntry(g.Key, NameOf(users[g.Key]), users[g.Key].AvatarFile,
                g.Count(r => r.Points > r.CpuPoints), g.Count(), g.Max(r => r.Points - r.CpuPoints)))
            .OrderByDescending(e => e.Wins).ThenByDescending(e => e.BestMargin).ThenBy(e => e.Games).Take(take).ToList();
    }

    // ================= Abzeichen & Profil =================
    public async Task<List<Badge>> BadgesAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        var b = new List<Badge>();
        var ratings = await db.Ratings.CountAsync(r => r.UserId == userId);
        if (ratings >= 1) b.Add(new("rater", "✍️", "Erste Bewertung", "Hat einen Artikel bewertet."));
        if (ratings >= 10) b.Add(new("critic", "🧐", "Kritiker:in", "Hat 10 Artikel bewertet."));
        if (await db.Wishes.AnyAsync(w => w.UserId == userId && w.IsDone))
            b.Add(new("wishdone", "🎯", "Wunscherfüller:in", "Ein eigener Wunsch kam ins Sortiment."));
        if (await db.Wishes.AnyAsync(w => w.UserId == userId && w.Likes.Count >= 5))
            b.Add(new("ideas", "💡", "Ideengeber:in", "Ein Wunsch mit mindestens 5 Likes."));
        if (await db.Orders.AnyAsync(o => o.UserId == userId && o.GiftToUserId != null && o.Status != OrderStatus.Storniert))
            b.Add(new("giver", "🎁", "Spendierfreudig", "Hat jemandem etwas ausgegeben."));
        if (await db.Posts.CountAsync(p => p.UserId == userId) >= 10)
            b.Add(new("talk", "💬", "Plaudertasche", "10 Beiträge auf der Pinnwand."));
        if (await db.PollVotes.CountAsync(v => v.UserId == userId) >= 3)
            b.Add(new("voter", "🗳️", "Mitbestimmer:in", "Bei 3 Umfragen abgestimmt."));
        var pong = await db.PongResults.Where(r => r.UserId == userId).ToListAsync();
        if (pong.Any(r => r.Points > r.CpuPoints)) b.Add(new("pong", "🏓", "Pong-Sieger:in", "Hat den Computer im Pong besiegt."));
        if (pong.Any(r => r.Points == 7 && r.CpuPoints == 0)) b.Add(new("pong70", "🏆", "Pong-Legende", "7:0 gegen den Computer."));
        if (await db.Orders.CountAsync(o => o.UserId == userId && o.Status != OrderStatus.Storniert) >= 20)
            b.Add(new("regular", "🛒", "Stammkund:in", "20 Bestellungen im Kiosk."));
        return b;
    }

    /// <summary>Profil: Abzeichen, Lieblingsprodukt und Geburtstag nur, wenn die Person ihr Profil öffentlich gemacht hat
    /// (oder sie es selbst ansieht). Bewertungen sind ohnehin öffentlich.</summary>
    public async Task<ProfileView?> GetProfileAsync(int userId, bool full)
    {
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return null;
        var show = full || u.PublicProfile;
        var fav = show && u.FavoriteArticleId is not null
            ? await db.Articles.Where(a => a.Id == u.FavoriteArticleId).Select(a => a.Name).FirstOrDefaultAsync() : null;
        var ratings = await db.Ratings.AsNoTracking().Where(r => r.UserId == userId).OrderByDescending(r => r.UpdatedAt).Take(5)
            .Join(db.Articles, r => r.ArticleId, a => a.Id, (r, a) => new { r, a.Name }).ToListAsync();
        var openWishes = await db.Wishes.CountAsync(w => w.UserId == userId && !w.IsDone);
        return new ProfileView(u, show ? await BadgesAsync(userId) : new List<Badge>(), fav,
            ratings.Select(x => (x.r, x.Name)).ToList(), openWishes);
    }

    /// <summary>Profilbild für andere nur, wenn die Person selbst etwas Öffentliches gemacht hat.</summary>
    public async Task<bool> IsVisibleAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Users.AnyAsync(u => u.Id == userId && u.PublicProfile)
            || await db.Ratings.AnyAsync(r => r.UserId == userId)
            || await db.Wishes.AnyAsync(w => w.UserId == userId)
            || await db.Posts.AnyAsync(p => p.UserId == userId)
            || await db.PongResults.AnyAsync(p => p.UserId == userId)
            || await db.Users.AnyAsync(u => u.Id == userId && u.BirthMonth != null);
    }
}

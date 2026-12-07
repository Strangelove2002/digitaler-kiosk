using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public record WishView(Wish Wish, int Likes, bool LikedByMe);

/// <summary>Wunschliste: Kunden schlagen Produkte vor, andere liken sie.</summary>
public class WishService
{
    public const int MaxOpenPerUser = 5;
    private readonly IDbContextFactory<KioskDbContext> _factory;

    public WishService(IDbContextFactory<KioskDbContext> factory) => _factory = factory;

    private static string Norm(string s) => string.Join(' ', s.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Offene Wünsche (meiste Likes zuerst), danach die zuletzt umgesetzten.</summary>
    public async Task<List<WishView>> ListAsync(int me)
    {
        await using var db = _factory.CreateDbContext();
        var rows = await db.Wishes.AsNoTracking().Include(w => w.User)
            .Select(w => new { w, Likes = w.Likes.Count, Mine = w.Likes.Any(l => l.UserId == me) })
            .ToListAsync();
        var open = rows.Where(r => !r.w.IsDone).OrderByDescending(r => r.Likes).ThenByDescending(r => r.w.CreatedAt);
        var done = rows.Where(r => r.w.IsDone).OrderByDescending(r => r.w.DoneAt).Take(20);
        return open.Concat(done).Select(r => new WishView(r.w, r.Likes, r.Mine)).ToList();
    }

    public async Task<Result<Wish>> CreateAsync(int userId, string? name, string? note)
    {
        name = (name ?? "").Trim();
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (name.Length < 2) return Result<Wish>.Fail("Bitte gib an, was du dir wünschst.");
        if (name.Length > 80) return Result<Wish>.Fail("Der Wunsch darf höchstens 80 Zeichen lang sein.");
        if (note is { Length: > 300 }) return Result<Wish>.Fail("Die Notiz darf höchstens 300 Zeichen lang sein.");

        await using var db = _factory.CreateDbContext();
        if (await db.Wishes.CountAsync(w => w.UserId == userId && !w.IsDone) >= MaxOpenPerUser)
            return Result<Wish>.Fail($"Du kannst höchstens {MaxOpenPerUser} offene Wünsche haben. Lösch einen älteren oder warte, bis einer erfüllt ist.");
        var key = Norm(name);
        var open = await db.Wishes.Where(w => !w.IsDone).Select(w => new { w.Id, w.Name }).ToListAsync();
        if (open.Any(w => Norm(w.Name) == key))
            return Result<Wish>.Fail("Diesen Wunsch gibt es schon – gib ihm einfach ein Like.");
        var wish = new Wish { UserId = userId, Name = name, Note = note };
        db.Wishes.Add(wish);
        await db.SaveChangesAsync();
        return Result<Wish>.Success(wish);
    }

    public async Task<Result<int>> LikeAsync(int userId, int wishId, bool like)
    {
        await using var db = _factory.CreateDbContext();
        var w = await db.Wishes.FirstOrDefaultAsync(x => x.Id == wishId);
        if (w is null) return Result<int>.Fail("Wunsch nicht gefunden.");
        if (w.UserId == userId) return Result<int>.Fail("Deinen eigenen Wunsch kannst du nicht liken.");
        if (w.IsDone) return Result<int>.Fail("Dieser Wunsch ist schon erfüllt.");
        var existing = await db.WishLikes.FirstOrDefaultAsync(l => l.WishId == wishId && l.UserId == userId);
        if (like && existing is null) db.WishLikes.Add(new WishLike { WishId = wishId, UserId = userId });
        if (!like && existing is not null) db.WishLikes.Remove(existing);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { /* gleichzeitig geliked – egal */ }
        return Result<int>.Success(await db.WishLikes.CountAsync(l => l.WishId == wishId));
    }

    /// <summary>Löschen: eigener Wunsch oder als Admin (wird dann protokolliert).</summary>
    public async Task<Result> DeleteAsync(int userId, bool isAdmin, int wishId, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var w = await db.Wishes.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == wishId);
        if (w is null) return Result.Fail("Wunsch nicht gefunden.");
        if (w.UserId != userId && !isAdmin) return Result.Fail("Du kannst nur deine eigenen Wünsche löschen.");
        db.Wishes.Remove(w);
        if (w.UserId != userId)
            Audit.Add(db, actor, "Wunsch gelöscht", null, details: $"„{w.Name}“ von {w.User?.Username}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> SetDoneAsync(int wishId, bool done, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var w = await db.Wishes.Include(x => x.Likes).FirstOrDefaultAsync(x => x.Id == wishId);
        if (w is null) return Result.Fail("Wunsch nicht gefunden.");
        if (done && !w.IsDone)
        {
            // „Dein Wunsch ist da!“ – an die Person mit dem Wunsch und alle, die ihn geliked haben
            CommunityLog.Notify(db, w.UserId, "wish", $"🌟 Dein Wunsch ist da: „{w.Name}“ gibt es jetzt im Kiosk!");
            foreach (var l in w.Likes.Where(l => l.UserId != w.UserId))
                CommunityLog.Notify(db, l.UserId, "wish", $"🌟 Ein Wunsch, den du geliked hast, ist da: „{w.Name}“");
            CommunityLog.Activity(db, "wish", $"🌟 Wunsch erfüllt: {w.Name}", w.UserId);
        }
        w.IsDone = done;
        w.DoneAt = done ? DateTime.UtcNow : null;
        w.DoneBy = done ? actor : null;
        Audit.Add(db, actor, done ? "Wunsch erfüllt" : "Wunsch wieder offen", null, details: $"„{w.Name}“");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<bool> HasWishAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Wishes.AnyAsync(w => w.UserId == userId);
    }
}

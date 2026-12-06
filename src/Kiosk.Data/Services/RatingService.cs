using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public record RatingSummary(int ArticleId, double Average, int Count, Rating? Latest);

/// <summary>Sterne-Bewertungen (1–5) mit optionalem Kurztext. Bewerten darf nur, wer den Artikel gekauft hat.</summary>
public class RatingService
{
    public const int MaxComment = 300;
    private readonly IDbContextFactory<KioskDbContext> _factory;

    public RatingService(IDbContextFactory<KioskDbContext> factory) => _factory = factory;

    private static IQueryable<int> BoughtArticleIds(KioskDbContext db, int userId) =>
        db.OrderItems.Where(i => db.Orders.Any(o => o.Id == i.OrderId && o.UserId == userId && o.Status != OrderStatus.Storniert))
            .Select(i => i.ArticleId);

    /// <summary>Artikel, die der Nutzer gekauft hat (nicht storniert) – nur diese darf er bewerten.</summary>
    public async Task<HashSet<int>> GetBoughtArticleIdsAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return (await BoughtArticleIds(db, userId).Distinct().ToListAsync()).ToHashSet();
    }

    public async Task<Result<Rating>> RateAsync(int userId, int articleId, int stars, string? comment)
    {
        if (stars is < 1 or > 5) return Result<Rating>.Fail("Bitte 1 bis 5 Sterne vergeben.");
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (comment is { Length: > MaxComment }) return Result<Rating>.Fail($"Der Kommentar darf höchstens {MaxComment} Zeichen lang sein.");

        await using var db = _factory.CreateDbContext();
        if (!await db.Articles.AnyAsync(a => a.Id == articleId)) return Result<Rating>.Fail("Artikel nicht gefunden.");
        if (!await BoughtArticleIds(db, userId).AnyAsync(id => id == articleId))
            return Result<Rating>.Fail("Bewerten kannst du nur Artikel, die du gekauft hast.");

        var r = await db.Ratings.FirstOrDefaultAsync(x => x.ArticleId == articleId && x.UserId == userId);
        var now = DateTime.UtcNow;
        if (r is null)
        {
            r = new Rating { ArticleId = articleId, UserId = userId, CreatedAt = now };
            db.Ratings.Add(r);
            // Bewertungen sind ohnehin öffentlich – die erste kommt in die Neuigkeiten
            var u = await db.Users.AsNoTracking().FirstAsync(x => x.Id == userId);
            var art = await db.Articles.AsNoTracking().FirstAsync(x => x.Id == articleId);
            CommunityLog.Activity(db, "rating",
                $"{(string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName)} hat {art.Name} bewertet: {CommunityLog.Stars(stars)}",
                userId, articleId);
        }
        r.Stars = stars;
        r.Comment = comment;
        r.UpdatedAt = now;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Result<Rating>.Fail("Die Bewertung wurde gleichzeitig gespeichert. Bitte neu laden."); }
        return Result<Rating>.Success(r);
    }

    public async Task<Result> DeleteOwnAsync(int userId, int articleId)
    {
        await using var db = _factory.CreateDbContext();
        var n = await db.Ratings.Where(r => r.UserId == userId && r.ArticleId == articleId).ExecuteDeleteAsync();
        await db.Activities.Where(x => x.Kind == "rating" && x.UserId == userId && x.ArticleId == articleId).ExecuteDeleteAsync();
        return n > 0 ? Result.Success() : Result.Fail("Keine Bewertung vorhanden.");
    }

    /// <summary>Admin: unpassende Bewertung entfernen (wird protokolliert).</summary>
    public async Task<Result> DeleteAsync(int ratingId, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var r = await db.Ratings.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == ratingId);
        if (r is null) return Result.Fail("Bewertung nicht gefunden.");
        var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == r.ArticleId);
        db.Ratings.Remove(r);
        await db.Activities.Where(x => x.Kind == "rating" && x.UserId == r.UserId && x.ArticleId == r.ArticleId).ExecuteDeleteAsync();
        Audit.Add(db, actor, "Bewertung gelöscht", a, details:
            $"{r.Stars} Sterne von {r.User?.Username}{(r.Comment is null ? "" : $": „{r.Comment}“")}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Bewertungen eines Artikels, neueste zuerst.</summary>
    public async Task<List<Rating>> GetForArticleAsync(int articleId, int take = 100)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Ratings.AsNoTracking().Include(r => r.User).Where(r => r.ArticleId == articleId)
            .OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id).Take(take).ToListAsync();
    }

    /// <summary>Durchschnitt, Anzahl und letzte Bewertung je Artikel.</summary>
    public async Task<Dictionary<int, RatingSummary>> GetSummariesAsync()
    {
        await using var db = _factory.CreateDbContext();
        var all = await db.Ratings.AsNoTracking().Include(r => r.User).ToListAsync();
        return all.GroupBy(r => r.ArticleId).ToDictionary(g => g.Key, g => new RatingSummary(g.Key,
            Math.Round(g.Average(r => r.Stars), 1), g.Count(),
            g.OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id).First()));
    }

    public async Task<Dictionary<int, Rating>> GetOwnAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Ratings.AsNoTracking().Where(r => r.UserId == userId).ToDictionaryAsync(r => r.ArticleId);
    }

    /// <summary>Hat der Nutzer mindestens eine Bewertung? Nur dann ist sein Profilbild für andere sichtbar.</summary>
    public async Task<bool> HasRatedAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Ratings.AnyAsync(r => r.UserId == userId);
    }
}

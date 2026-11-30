using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

/// <summary>Favoriten je Nutzer. Die Nutzer-ID kommt immer aus der Anmeldung, nie aus der Anfrage.</summary>
public class FavoriteService
{
    private readonly IDbContextFactory<KioskDbContext> _factory;
    public FavoriteService(IDbContextFactory<KioskDbContext> factory) => _factory = factory;

    public async Task<List<int>> ListAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Favorites.AsNoTracking().Where(f => f.UserId == userId).Select(f => f.ArticleId).ToListAsync();
    }

    /// <summary>Setzt oder entfernt einen Favoriten. Gibt false zurück, wenn der Artikel nicht existiert.</summary>
    public async Task<bool> SetAsync(int userId, int articleId, bool favorite)
    {
        await using var db = _factory.CreateDbContext();
        if (!await db.Articles.AnyAsync(a => a.Id == articleId)) return false;
        var existing = await db.Favorites.FirstOrDefaultAsync(f => f.UserId == userId && f.ArticleId == articleId);
        if (favorite && existing is null) db.Favorites.Add(new Favorite { UserId = userId, ArticleId = articleId });
        if (!favorite && existing is not null) db.Favorites.Remove(existing);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { /* doppelt angeklickt: Favorit existiert bereits */ }
        return true;
    }
}

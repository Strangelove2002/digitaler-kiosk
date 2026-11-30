using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public class StockService
{
    private readonly IDbContextFactory<KioskDbContext> _factory;
    private readonly KioskOptions _options;

    public StockService(IDbContextFactory<KioskDbContext> factory, KioskOptions options)
    {
        _factory = factory;
        _options = options;
    }

    /// <summary>
    /// Manuelle Lagerbuchung. Menge ist bei Ein-/Ausbuchungen immer positiv (die Richtung ergibt sich aus
    /// dem Buchungstyp); nur die Inventurkorrektur darf ein Vorzeichen haben.
    /// </summary>
    public async Task<Result<Article>> BookAsync(int articleId, MovementType type, int quantity, string? note, string actor)
    {
        if (type == MovementType.Stornierung)
            return Result<Article>.Fail("Dieser Buchungstyp entsteht nur durch das Stornieren einer Bestellung.");

        int delta;
        if (type == MovementType.Inventurkorrektur)
        {
            if (quantity == 0) return Result<Article>.Fail("Die Korrekturmenge darf nicht 0 sein.");
            delta = quantity;
        }
        else
        {
            if (quantity <= 0) return Result<Article>.Fail("Die Menge muss größer als 0 sein.");
            delta = type == MovementType.Wareneingang ? quantity : -quantity;
        }

        await using var db = _factory.CreateDbContext();
        var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == articleId);
        if (a is null) return Result<Article>.Fail("Artikel nicht gefunden.");

        var newStock = a.Stock + delta;
        if (newStock < 0 && !_options.AllowNegativeStock)
            return Result<Article>.Fail($"Nicht genug Bestand: vorhanden {a.Stock}, gewünscht {-delta}.");

        a.Stock = newStock;
        a.Version++;
        db.StockMovements.Add(new StockMovement
        {
            ArticleId = a.Id, Type = type, Quantity = delta, StockAfter = newStock,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(), Actor = actor,
            UnitCost = a.PurchasePrice
        });

        var action = type == MovementType.Inventurkorrektur ? "Inventurkorrektur" : delta > 0 ? "Einbuchung" : "Ausbuchung";
        decimal? amount = type == MovementType.Verkauf ? -delta * a.CurrentPrice(DateTime.UtcNow) : null;
        Audit.Add(db, actor, action, a, delta, amount,
            $"{type}{(string.IsNullOrWhiteSpace(note) ? "" : ": " + note.Trim())} (Bestand danach {newStock})");

        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException)
        {
            return Result<Article>.Fail("Der Bestand wurde gleichzeitig geändert. Bitte neu laden und erneut versuchen.");
        }
        return Result<Article>.Success(a);
    }

    public async Task<List<StockMovement>> GetMovementsAsync(int? articleId = null, DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.StockMovements.AsNoTracking().Include(m => m.Article).AsQueryable();
        if (articleId is not null) q = q.Where(m => m.ArticleId == articleId);
        if (fromUtc is not null) q = q.Where(m => m.CreatedAt >= fromUtc);
        if (toUtc is not null) q = q.Where(m => m.CreatedAt <= toUtc);
        return await q.OrderByDescending(m => m.CreatedAt).ToListAsync();
    }
}

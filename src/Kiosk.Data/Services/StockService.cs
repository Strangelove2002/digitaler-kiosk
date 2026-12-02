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
    /// <param name="unitCost">Nur Wareneingang/Inventur-Plus: Einkaufspreis je Stück dieser Charge. Null = hinterlegter Einkaufspreis.
    /// Ein abweichender Preis wird zum neuen Einkaufspreis des Artikels.</param>
    /// <param name="batchNote">Zusatzinfo für die Charge, z. B. die Gebinde-Angabe.</param>
    public async Task<Result<Article>> BookAsync(int articleId, MovementType type, int quantity, string? note, string actor,
        decimal? unitCost = null, string? batchNote = null)
    {
        if (unitCost is < 0 or > 100_000) return Result<Article>.Fail("Bitte einen gültigen Einkaufspreis eingeben.");
        if (unitCost is not null) unitCost = Math.Round(unitCost.Value, 2, MidpointRounding.AwayFromZero);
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

        decimal? moveCost;
        if (delta > 0)
        {
            // Zugang: neue Charge mit eigenem Einkaufspreis
            if (type == MovementType.Wareneingang && unitCost is not null && unitCost != a.PurchasePrice)
            {
                Audit.Add(db, actor, "Einkaufspreis", a, amount: unitCost,
                    details: $"{(a.PurchasePrice is null ? "–" : $"{a.PurchasePrice:0.00}")} → {unitCost:0.00} (Wareneingang)");
                db.PurchasePriceHistory.Add(new PurchasePriceChange { ArticleId = a.Id, Price = unitCost, Actor = actor });
                a.PurchasePrice = unitCost;
            }
            moveCost = unitCost ?? a.PurchasePrice;
            // Bei negativem Bestand ist ein Teil der Ware schon verkauft – nur der Rest bleibt in der Charge
            var remaining = Math.Clamp(newStock, 0, delta);
            var batch = Batches.Add(db, a, delta, moveCost,
                batchNote ?? (string.IsNullOrWhiteSpace(note) ? type.ToString() : note), actor);
            batch.Remaining = remaining;
        }
        else
        {
            moveCost = await Batches.ConsumeAsync(db, a, -delta);
        }

        a.Stock = newStock;
        a.Version++;
        db.StockMovements.Add(new StockMovement
        {
            ArticleId = a.Id, Type = type, Quantity = delta, StockAfter = newStock,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(), Actor = actor,
            UnitCost = moveCost,
            // Manueller Verkauf zählt in der Auswertung zum Umsatz – mit dem Preis, der gerade gilt (inkl. Angebot)
            UnitPrice = type == MovementType.Verkauf ? a.CurrentPrice(DateTime.UtcNow) : null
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

    /// <summary>Rechnet eine Gebinde-Einbuchung (z. B. 2 Kästen à 20 für 31,98 €) in Stückzahl und Stückpreis um.</summary>
    public static Result<(int Quantity, decimal UnitCost, string Note)> FromPacks(int packs, int perPack, decimal total, string? packName)
    {
        if (packs <= 0) return Result<(int, decimal, string)>.Fail("Bitte die Anzahl der Packungen angeben.");
        if (perPack <= 0) return Result<(int, decimal, string)>.Fail("Bitte angeben, wie viele Stück in einer Packung sind.");
        if (packs > 10_000 || perPack > 10_000) return Result<(int, decimal, string)>.Fail("Die Menge ist unrealistisch hoch.");
        if (total < 0 || total > 1_000_000) return Result<(int, decimal, string)>.Fail("Bitte einen gültigen Gesamtpreis eingeben.");
        var qty = packs * perPack;
        var unit = Math.Round(total / qty, 2, MidpointRounding.AwayFromZero);
        var name = string.IsNullOrWhiteSpace(packName) ? "Packung" : packName.Trim();
        if (name.Length > 30) name = name[..30];
        return Result<(int, decimal, string)>.Success((qty, unit,
            $"{packs} × {name} à {perPack} Stück für {total:0.00} € (≈ {unit:0.00} € je Stück)"));
    }

    /// <summary>
    /// Einkaufspreis einer Charge korrigieren (z. B. Tippfehler beim Einbuchen). Gilt für den Rest der Charge;
    /// bereits verkaufte Stück behalten in der Auswertung den alten Preis. Ist es die neueste Charge und war ihr
    /// Preis auch der hinterlegte Einkaufspreis, wird dieser mitkorrigiert.
    /// </summary>
    public async Task<Result<(StockBatch Batch, int AlreadySold)>> CorrectBatchCostAsync(int batchId, decimal unitCost, string actor)
    {
        if (unitCost is < 0 or > 100_000) return Result<(StockBatch, int)>.Fail("Bitte einen gültigen Einkaufspreis eingeben.");
        unitCost = Math.Round(unitCost, 2, MidpointRounding.AwayFromZero);
        await using var db = _factory.CreateDbContext();
        var b = await db.StockBatches.FirstOrDefaultAsync(x => x.Id == batchId);
        if (b is null) return Result<(StockBatch, int)>.Fail("Charge nicht gefunden.");
        if (b.UnitCost == unitCost) return Result<(StockBatch, int)>.Fail("Der Preis ist unverändert.");
        var a = await db.Articles.FirstAsync(x => x.Id == b.ArticleId);
        var old = b.UnitCost;
        b.UnitCost = unitCost;

        // Zugehörige Lagerbewegung (Wareneingang) mitkorrigieren, damit die Liste stimmt
        var from = b.ReceivedAt.AddSeconds(-10);
        var to = b.ReceivedAt.AddSeconds(10);
        var move = await db.StockMovements
            .Where(m => m.ArticleId == b.ArticleId && m.Quantity == b.Quantity && m.CreatedAt >= from && m.CreatedAt <= to)
            .OrderBy(m => m.Id).FirstOrDefaultAsync();
        if (move is not null && move.UnitCost == old) move.UnitCost = unitCost;

        var newest = await db.StockBatches.Where(x => x.ArticleId == b.ArticleId)
            .OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.Id).Select(x => x.Id).FirstAsync();
        if (newest == b.Id && a.PurchasePrice == old)
        {
            a.PurchasePrice = unitCost;
            a.Version++;
            db.PurchasePriceHistory.Add(new PurchasePriceChange { ArticleId = a.Id, Price = unitCost, Actor = actor });
        }
        var sold = b.Quantity - b.Remaining;
        Audit.Add(db, actor, "Charge korrigiert", a, amount: unitCost, details:
            $"Charge vom {KioskTime.ToLocal(DateTime.SpecifyKind(b.ReceivedAt, DateTimeKind.Utc)):dd.MM.yyyy}: "
            + $"{(old is null ? "–" : $"{old:0.00}")} → {unitCost:0.00} je Stück"
            + (sold > 0 ? $"; {sold} Stück waren schon verkauft (bleiben mit altem Preis)" : ""));
        await db.SaveChangesAsync();
        return Result<(StockBatch, int)>.Success((b, sold));
    }

    /// <summary>Chargen eines Artikels, neueste zuerst; standardmäßig nur noch vorhandene.</summary>
    public async Task<List<StockBatch>> GetBatchesAsync(int articleId, bool includeEmpty = false)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.StockBatches.AsNoTracking().Where(b => b.ArticleId == articleId);
        if (!includeEmpty) q = q.Where(b => b.Remaining > 0);
        return await q.OrderByDescending(b => b.ReceivedAt).ThenByDescending(b => b.Id).Take(200).ToListAsync();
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

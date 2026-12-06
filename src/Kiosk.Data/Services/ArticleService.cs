using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

/// <param name="PurchasePrice">Einkaufspreis je Stück; null = keiner hinterlegt. Bei UpdateAsync wird der Wert immer übernommen.</param>
public record ArticleInput(string Name, int CategoryId, decimal Price, int MinStock, int InitialStock = 0, decimal? PurchasePrice = null,
    int? SupplierId = null);

public class ArticleService
{
    private readonly IDbContextFactory<KioskDbContext> _factory;
    public ArticleService(IDbContextFactory<KioskDbContext> factory) => _factory = factory;

    private const string Stale = "Der Artikel wurde zwischenzeitlich geändert. Bitte neu laden und erneut versuchen.";

    public async Task<List<Category>> GetCategoriesAsync()
    {
        await using var db = _factory.CreateDbContext();
        return await db.Categories.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
    }

    public async Task<Result<Category>> AddCategoryAsync(string name, string actor)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return Result<Category>.Fail("Bitte einen Namen angeben.");
        await using var db = _factory.CreateDbContext();
        if (await db.Categories.AnyAsync(c => c.Name == name))
            return Result<Category>.Fail("Diese Kategorie existiert bereits.");
        var cat = new Category { Name = name };
        db.Categories.Add(cat);
        Audit.Add(db, actor, "Kategorie angelegt", details: name);
        await db.SaveChangesAsync();
        return Result<Category>.Success(cat);
    }

    public async Task<List<Article>> ListAsync(bool onlyActive = false, string? search = null, int? categoryId = null)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.Articles.AsNoTracking().Include(a => a.Category).AsQueryable();
        if (onlyActive) q = q.Where(a => a.IsActive);
        if (categoryId is not null) q = q.Where(a => a.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(a => a.Name.Contains(s));
        }
        return await q.OrderBy(a => a.Name).ToListAsync();
    }

    /// <summary>Aktive Artikel, deren Bestand den Mindestbestand erreicht oder unterschreitet.</summary>
    public async Task<List<Article>> GetLowStockAsync()
    {
        await using var db = _factory.CreateDbContext();
        return await db.Articles.AsNoTracking().Include(a => a.Category)
            .Where(a => a.IsActive && a.Stock <= a.MinStock).OrderBy(a => a.Name).ToListAsync();
    }

    private static string? Validate(ArticleInput i)
    {
        if (string.IsNullOrWhiteSpace(i.Name)) return "Bitte einen Artikelnamen angeben.";
        if (i.Price <= 0) return "Der Preis muss größer als 0 sein.";
        if (i.MinStock < 0) return "Der Mindestbestand darf nicht negativ sein.";
        if (i.InitialStock < 0) return "Der Anfangsbestand darf nicht negativ sein.";
        if (i.PurchasePrice is < 0) return "Der Einkaufspreis darf nicht negativ sein.";
        if (i.PurchasePrice is > 100_000) return "Der Einkaufspreis ist unrealistisch hoch.";
        return null;
    }

    public async Task<Result<Article>> CreateAsync(ArticleInput input, string actor)
    {
        var err = Validate(input);
        if (err is not null) return Result<Article>.Fail(err);
        await using var db = _factory.CreateDbContext();
        if (!await db.Categories.AnyAsync(c => c.Id == input.CategoryId))
            return Result<Article>.Fail("Bitte eine gültige Kategorie wählen.");
        if (input.SupplierId is not null && !await db.Users.AnyAsync(u => u.Id == input.SupplierId && u.IsSupplier))
            return Result<Article>.Fail("Der gewählte Lieferant existiert nicht.");

        var a = new Article
        {
            Name = input.Name.Trim(),
            CategoryId = input.CategoryId,
            Price = input.Price,
            MinStock = input.MinStock,
            Stock = input.InitialStock,
            PurchasePrice = input.PurchasePrice is null ? null : Math.Round(input.PurchasePrice.Value, 2),
            SupplierId = input.SupplierId
        };
        db.Articles.Add(a);
        // Der Audit-Eintrag nutzt den Namen; die Artikel-ID wird im Detailtext nachgetragen.
        Audit.Add(db, actor, "Artikel angelegt", a, input.InitialStock, input.Price, $"Preis {input.Price:0.00}");
        if (input.InitialStock > 0)
            db.StockMovements.Add(new StockMovement
            {
                Article = a, Type = MovementType.Wareneingang, Quantity = input.InitialStock,
                StockAfter = input.InitialStock, Note = "Anfangsbestand", Actor = actor, UnitCost = a.PurchasePrice
            });
        await db.SaveChangesAsync();
        if (input.InitialStock > 0) Batches.Add(db, a, input.InitialStock, a.PurchasePrice, "Anfangsbestand", actor);
        if (a.IsActive) CommunityLog.Activity(db, "article", $"🆕 Neu im Kiosk: {a.Name}", articleId: a.Id);
        if (a.PurchasePrice is not null)
            db.PurchasePriceHistory.Add(new PurchasePriceChange { ArticleId = a.Id, Price = a.PurchasePrice, Actor = actor });
        await db.SaveChangesAsync();
        return Result<Article>.Success(a);
    }

    /// <summary>Einkaufspreis-Historie eines Artikels, neueste zuerst.</summary>
    public async Task<List<PurchasePriceChange>> GetPurchaseHistoryAsync(int articleId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.PurchasePriceHistory.AsNoTracking().Where(h => h.ArticleId == articleId)
            .OrderByDescending(h => h.ValidFrom).ThenByDescending(h => h.Id).ToListAsync();
    }

    public async Task<Result<Article>> UpdateAsync(int id, ArticleInput input, string actor)
    {
        var err = Validate(input);
        if (err is not null) return Result<Article>.Fail(err);
        await using var db = _factory.CreateDbContext();
        var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
        if (a is null) return Result<Article>.Fail("Artikel nicht gefunden.");
        if (!await db.Categories.AnyAsync(c => c.Id == input.CategoryId))
            return Result<Article>.Fail("Bitte eine gültige Kategorie wählen.");

        if (input.SupplierId is not null && !await db.Users.AnyAsync(u => u.Id == input.SupplierId && u.IsSupplier))
            return Result<Article>.Fail("Der gewählte Lieferant existiert nicht.");
        if (a.SupplierId != input.SupplierId)
        {
            Audit.Add(db, actor, "Lieferant zugeordnet", a, details: input.SupplierId is null ? "kein Lieferant" : $"Lieferant #{input.SupplierId}");
            a.SupplierId = input.SupplierId;
        }

        var newCost = input.PurchasePrice is null ? (decimal?)null : Math.Round(input.PurchasePrice.Value, 2);
        if (a.PurchasePrice != newCost)
        {
            Audit.Add(db, actor, "Einkaufspreis", a, amount: newCost,
                details: $"{(a.PurchasePrice is null ? "–" : $"{a.PurchasePrice:0.00}")} → {(newCost is null ? "–" : $"{newCost:0.00}")}");
            db.PurchasePriceHistory.Add(new PurchasePriceChange { ArticleId = a.Id, Price = newCost, Actor = actor });
            a.PurchasePrice = newCost;
        }

        if (a.Price != input.Price)
        {
            Audit.Add(db, actor, "Preisänderung", a, amount: input.Price, details: $"{a.Price:0.00} → {input.Price:0.00}");
            a.Price = input.Price;
        }

        var name = input.Name.Trim();
        var changes = new List<string>();
        if (a.Name != name) { changes.Add($"Name: {a.Name} → {name}"); a.Name = name; }
        if (a.CategoryId != input.CategoryId) { changes.Add("Kategorie geändert"); a.CategoryId = input.CategoryId; }
        if (a.MinStock != input.MinStock) { changes.Add($"Mindestbestand: {a.MinStock} → {input.MinStock}"); a.MinStock = input.MinStock; }
        if (changes.Count > 0) Audit.Add(db, actor, "Artikeländerung", a, details: string.Join("; ", changes));

        a.Version++;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Result<Article>.Fail(Stale); }
        return Result<Article>.Success(a);
    }

    /// <summary>Angebot setzen. Zeiten bitte als UTC übergeben (die Oberfläche rechnet Ortszeit um).</summary>
    public async Task<Result<Article>> SetSaleAsync(int id, decimal? salePrice, bool active,
        DateTime? startUtc, DateTime? endUtc, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
        if (a is null) return Result<Article>.Fail("Artikel nicht gefunden.");

        if (active)
        {
            if (salePrice is null or <= 0) return Result<Article>.Fail("Bitte einen Angebotspreis größer als 0 angeben.");
            if (salePrice >= a.Price) return Result<Article>.Fail("Der Angebotspreis muss unter dem regulären Preis liegen.");
            if (startUtc is not null && endUtc is not null && endUtc < startUtc)
                return Result<Article>.Fail("Das Angebotsende liegt vor dem Beginn.");
        }

        a.SalePrice = salePrice;
        a.SaleActive = active;
        a.SaleStart = startUtc;
        a.SaleEnd = endUtc;
        a.Version++;

        var detail = active
            ? $"Angebot {salePrice:0.00} statt {a.Price:0.00}" +
              (startUtc is null && endUtc is null ? "" : $" ({startUtc:dd.MM.yyyy} – {endUtc:dd.MM.yyyy})")
            : "Angebot beendet";
        Audit.Add(db, actor, "Angebotsänderung", a, amount: active ? salePrice : null, details: detail);

        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Result<Article>.Fail(Stale); }
        return Result<Article>.Success(a);
    }

    public async Task<Result> SetActiveAsync(int id, bool active, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == id);
        if (a is null) return Result.Fail("Artikel nicht gefunden.");
        if (a.IsActive == active) return Result.Success();
        a.IsActive = active;
        a.Version++;
        Audit.Add(db, actor, active ? "Artikel aktiviert" : "Artikel deaktiviert", a);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Result.Fail(Stale); }
        return Result.Success();
    }
}

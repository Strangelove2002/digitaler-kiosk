using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public record SupplierRequestInput(SupplierRequestType Type, int? ArticleId, string? Name, int? CategoryId,
    decimal? SuggestedPrice, decimal? PurchasePrice, int? Quantity, string? Note);

/// <summary>Was der Admin bei der Genehmigung festlegen oder überschreiben kann.</summary>
public record ApprovalInput(decimal? Price, decimal? PurchasePrice, int? CategoryId, int? MinStock, string? Note);

public record SupplierRequestView(SupplierRequest Request, string SupplierName, string SupplierUsername, string? ArticleName,
    decimal? CurrentPurchasePrice, decimal? CurrentPrice, int? CurrentStock);

public record SupplierSummary(int UserId, string Username, string DisplayName, int Articles, int PendingRequests,
    decimal OpenAmount, decimal PaidAmount);

/// <summary>
/// Lieferanten melden neue Artikel, neue Einkaufspreise und Lieferungen. Nichts davon wirkt sofort:
/// Ein Admin genehmigt oder lehnt ab. Genehmigte Lieferungen (auch der Anfangsbestand neuer Artikel)
/// ergeben einen offenen Betrag an den Lieferanten, den der Admin als bezahlt markiert.
/// </summary>
public class SupplierService
{
    private const decimal MaxAmount = 100_000m;
    private readonly IDbContextFactory<KioskDbContext> _factory;
    private readonly ArticleService _articles;
    private readonly StockService _stock;

    public SupplierService(IDbContextFactory<KioskDbContext> factory, ArticleService articles, StockService stock)
    {
        _factory = factory;
        _articles = articles;
        _stock = stock;
    }

    private static decimal? Money(decimal? v) => v is null ? null : Math.Round(v.Value, 2);

    // =================================================================
    // Lieferant
    // =================================================================
    public async Task<Result<SupplierRequest>> SubmitAsync(int supplierId, SupplierRequestInput input)
    {
        await using var db = _factory.CreateDbContext();
        var supplier = await db.Users.FirstOrDefaultAsync(u => u.Id == supplierId);
        if (supplier is null || !supplier.IsSupplier || supplier.IsLocked)
            return Result<SupplierRequest>.Fail("Dieses Konto ist nicht als Lieferant freigeschaltet.");
        if (!Enum.IsDefined(input.Type)) return Result<SupplierRequest>.Fail("Unbekannte Meldung.");

        var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
        if (note is { Length: > 500 }) return Result<SupplierRequest>.Fail("Die Notiz ist zu lang (max. 500 Zeichen).");
        var cost = Money(input.PurchasePrice);
        if (cost is < 0 or > MaxAmount) return Result<SupplierRequest>.Fail("Bitte einen gültigen Einkaufspreis angeben.");
        var qty = input.Quantity;
        if (qty is < 0 or > 100_000) return Result<SupplierRequest>.Fail("Bitte eine gültige Menge angeben.");

        var req = new SupplierRequest { SupplierId = supplierId, Type = input.Type, Note = note };
        string summary;
        switch (input.Type)
        {
            case SupplierRequestType.NewArticle:
            {
                var name = (input.Name ?? "").Trim();
                if (name.Length is < 2 or > 128) return Result<SupplierRequest>.Fail("Bitte einen Artikelnamen angeben.");
                if (cost is null or 0m) return Result<SupplierRequest>.Fail("Bitte den Einkaufspreis angeben, den du bekommen möchtest.");
                var price = Money(input.SuggestedPrice);
                if (price is null or <= 0m or > MaxAmount) return Result<SupplierRequest>.Fail("Bitte einen gültigen Verkaufspreis-Vorschlag angeben.");
                if (input.CategoryId is not null && !await db.Categories.AnyAsync(c => c.Id == input.CategoryId))
                    return Result<SupplierRequest>.Fail("Bitte eine gültige Kategorie wählen.");
                if (await db.SupplierRequests.AnyAsync(r => r.SupplierId == supplierId && r.Status == SupplierRequestStatus.Pending
                                                            && r.Type == SupplierRequestType.NewArticle && r.Name == name))
                    return Result<SupplierRequest>.Fail("Für diesen Artikel liegt bereits eine offene Meldung vor.");
                req.Name = name; req.CategoryId = input.CategoryId; req.SuggestedPrice = price;
                req.PurchasePrice = cost; req.Quantity = qty ?? 0;
                summary = $"Neuer Artikel „{name}“, EK {cost:0.00}, Menge {req.Quantity}";
                break;
            }
            case SupplierRequestType.PriceChange:
            {
                var art = await OwnArticleAsync(db, supplierId, input.ArticleId);
                if (art is null) return Result<SupplierRequest>.Fail("Diesen Artikel lieferst du nicht.");
                if (cost is null or 0m) return Result<SupplierRequest>.Fail("Bitte den neuen Einkaufspreis angeben.");
                if (cost == art.PurchasePrice) return Result<SupplierRequest>.Fail("Das ist bereits der aktuelle Einkaufspreis.");
                req.ArticleId = art.Id; req.PurchasePrice = cost;
                summary = $"Preisänderung „{art.Name}“: {art.PurchasePrice:0.00} → {cost:0.00}";
                break;
            }
            default:
            {
                var art = await OwnArticleAsync(db, supplierId, input.ArticleId);
                if (art is null) return Result<SupplierRequest>.Fail("Diesen Artikel lieferst du nicht.");
                if (qty is null or <= 0) return Result<SupplierRequest>.Fail("Bitte die gelieferte Menge angeben.");
                if (cost is <= 0 or > MaxAmount) return Result<SupplierRequest>.Fail("Bitte einen gültigen Preis je Stück angeben.");
                req.ArticleId = art.Id; req.Quantity = qty;
                req.PurchasePrice = cost;   // optional: Preis je Stück speziell für diese Lieferung (Charge)
                summary = $"Lieferung „{art.Name}“: {qty} Stück" + (cost is null ? "" : $" à {cost:0.00}");
                break;
            }
        }

        db.SupplierRequests.Add(req);
        Audit.Add(db, supplier.Username, "Lieferanten-Meldung", details: summary);
        await db.SaveChangesAsync();
        return Result<SupplierRequest>.Success(req);
    }

    public async Task<Result> WithdrawAsync(int supplierId, int requestId)
    {
        await using var db = _factory.CreateDbContext();
        var r = await db.SupplierRequests.FirstOrDefaultAsync(x => x.Id == requestId && x.SupplierId == supplierId);
        if (r is null) return Result.Fail("Meldung nicht gefunden.");
        if (r.Status != SupplierRequestStatus.Pending) return Result.Fail("Die Meldung wurde bereits bearbeitet.");
        r.Status = SupplierRequestStatus.Withdrawn;
        r.DecidedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<List<Article>> GetOwnArticlesAsync(int supplierId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Articles.AsNoTracking().Include(a => a.Category)
            .Where(a => a.SupplierId == supplierId).OrderBy(a => a.Name).ToListAsync();
    }

    private static Task<Article?> OwnArticleAsync(KioskDbContext db, int supplierId, int? articleId) =>
        articleId is null ? Task.FromResult<Article?>(null)
            : db.Articles.FirstOrDefaultAsync(a => a.Id == articleId && a.SupplierId == supplierId);

    // =================================================================
    // Lesen (Lieferant: nur eigene; Admin: alle)
    // =================================================================
    public async Task<List<SupplierRequestView>> GetRequestsAsync(int? supplierId = null, bool onlyPending = false)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.SupplierRequests.AsNoTracking().AsQueryable();
        if (supplierId is not null) q = q.Where(r => r.SupplierId == supplierId);
        if (onlyPending) q = q.Where(r => r.Status == SupplierRequestStatus.Pending);
        var list = await q.OrderByDescending(r => r.Status == SupplierRequestStatus.Pending).ThenByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id).Take(500).ToListAsync();
        var userIds = list.Select(r => r.SupplierId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
        var artIds = list.Where(r => r.ArticleId != null).Select(r => r.ArticleId!.Value).Distinct().ToList();
        var arts = await db.Articles.AsNoTracking().Where(a => artIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id);
        var now = DateTime.UtcNow;
        return list.Select(r =>
        {
            users.TryGetValue(r.SupplierId, out var u);
            Article? a = r.ArticleId is null ? null : arts.GetValueOrDefault(r.ArticleId.Value);
            return new SupplierRequestView(r, u?.DisplayName ?? "", u?.Username ?? "", a?.Name ?? r.Name,
                a?.PurchasePrice, a?.CurrentPrice(now), a?.Stock);
        }).ToList();
    }

    public async Task<List<(SupplierPayable Payable, string SupplierName)>> GetPayablesAsync(int? supplierId = null)
    {
        await using var db = _factory.CreateDbContext();
        var q = from p in db.SupplierPayables.AsNoTracking()
                join u in db.Users.AsNoTracking() on p.SupplierId equals u.Id
                select new { p, u.DisplayName };
        if (supplierId is not null) q = q.Where(x => x.p.SupplierId == supplierId);
        var list = await q.OrderBy(x => x.p.IsPaid).ThenByDescending(x => x.p.CreatedAt).Take(1000).ToListAsync();
        return list.Select(x => (x.p, x.DisplayName)).ToList();
    }

    public async Task<List<SupplierSummary>> GetSuppliersAsync()
    {
        await using var db = _factory.CreateDbContext();
        var suppliers = await db.Users.AsNoTracking().Where(u => u.IsSupplier).OrderBy(u => u.DisplayName).ToListAsync();
        var ids = suppliers.Select(s => s.Id).ToList();
        var articleCounts = await db.Articles.Where(a => a.SupplierId != null && ids.Contains(a.SupplierId.Value))
            .GroupBy(a => a.SupplierId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var pending = await db.SupplierRequests.Where(r => ids.Contains(r.SupplierId) && r.Status == SupplierRequestStatus.Pending)
            .GroupBy(r => r.SupplierId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var payables = await db.SupplierPayables.AsNoTracking().Where(p => ids.Contains(p.SupplierId))
            .Select(p => new { p.SupplierId, p.Amount, p.IsPaid }).ToListAsync();
        return suppliers.Select(s => new SupplierSummary(s.Id, s.Username, s.DisplayName,
            articleCounts.FirstOrDefault(x => x.Key == s.Id)?.Count ?? 0,
            pending.FirstOrDefault(x => x.Key == s.Id)?.Count ?? 0,
            payables.Where(p => p.SupplierId == s.Id && !p.IsPaid).Sum(p => p.Amount),
            payables.Where(p => p.SupplierId == s.Id && p.IsPaid).Sum(p => p.Amount))).ToList();
    }

    public async Task<int> CountPendingAsync()
    {
        await using var db = _factory.CreateDbContext();
        return await db.SupplierRequests.CountAsync(r => r.Status == SupplierRequestStatus.Pending);
    }

    // =================================================================
    // Admin: genehmigen, ablehnen, bezahlen
    // =================================================================
    public async Task<Result> ApproveAsync(int requestId, ApprovalInput input, string actor)
    {
        SupplierRequest r;
        string supplierName;
        await using (var db = _factory.CreateDbContext())
        {
            var found = await db.SupplierRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == requestId);
            if (found is null) return Result.Fail("Meldung nicht gefunden.");
            if (found.Status != SupplierRequestStatus.Pending) return Result.Fail("Die Meldung wurde bereits bearbeitet.");
            r = found;
            supplierName = (await db.Users.AsNoTracking().FirstAsync(u => u.Id == r.SupplierId)).Username;
        }
        var by = $"{actor} (Lieferung {supplierName})";
        var cost = Money(input.PurchasePrice) ?? r.PurchasePrice;
        if (cost is < 0 or > MaxAmount) return Result.Fail("Bitte einen gültigen Einkaufspreis angeben.");

        // Meldung zuerst „reservieren“, damit ein Doppelklick oder zwei Admins sie nicht zweimal buchen.
        await using (var db = _factory.CreateDbContext())
        {
            var claimed = await db.SupplierRequests
                .Where(x => x.Id == requestId && x.Status == SupplierRequestStatus.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, SupplierRequestStatus.Approved));
            if (claimed == 0) return Result.Fail("Die Meldung wurde bereits bearbeitet.");
        }
        var result = await ApplyApprovalAsync(r, input, actor, by, supplierName, cost);
        if (!result.Ok)
        {
            await using var db = _factory.CreateDbContext();
            await db.SupplierRequests.Where(x => x.Id == requestId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, SupplierRequestStatus.Pending));
        }
        return result;
    }

    private async Task<Result> ApplyApprovalAsync(SupplierRequest r, ApprovalInput input, string actor, string by,
        string supplierName, decimal? cost)
    {
        var requestId = r.Id;

        int articleId;
        int deliveredQty = 0;
        switch (r.Type)
        {
            case SupplierRequestType.NewArticle:
            {
                var price = Money(input.Price) ?? r.SuggestedPrice ?? 0;
                var categoryId = input.CategoryId ?? r.CategoryId;
                if (categoryId is null) return Result.Fail("Bitte eine Kategorie für den Artikel wählen.");
                var created = await _articles.CreateAsync(new ArticleInput(r.Name ?? "", categoryId.Value, price,
                    input.MinStock ?? 0, r.Quantity ?? 0, cost, r.SupplierId), by);
                if (!created.Ok) return Result.Fail(created.Error!);
                articleId = created.Value!.Id;
                deliveredQty = r.Quantity ?? 0;
                break;
            }
            case SupplierRequestType.PriceChange:
            {
                await using var db = _factory.CreateDbContext();
                var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == r.ArticleId);
                if (a is null) return Result.Fail("Der Artikel existiert nicht mehr.");
                Audit.Add(db, actor, "Einkaufspreis", a, amount: cost,
                    details: $"{(a.PurchasePrice is null ? "–" : $"{a.PurchasePrice:0.00}")} → {cost:0.00} (Meldung von {supplierName})");
                db.PurchasePriceHistory.Add(new PurchasePriceChange { ArticleId = a.Id, Price = cost, Actor = by });
                a.PurchasePrice = cost;
                a.Version++;
                await db.SaveChangesAsync();
                articleId = a.Id;
                break;
            }
            default:
            {
                articleId = r.ArticleId ?? 0;
                // Fehlt beim Artikel noch ein Einkaufspreis, kann der Admin ihn bei der Genehmigung setzen
                if (input.PurchasePrice is not null)
                {
                    await using var db = _factory.CreateDbContext();
                    var a = await db.Articles.FirstOrDefaultAsync(x => x.Id == articleId);
                    if (a is null) return Result.Fail("Der Artikel existiert nicht mehr.");
                    if (a.PurchasePrice != cost)
                    {
                        db.PurchasePriceHistory.Add(new PurchasePriceChange { ArticleId = a.Id, Price = cost, Actor = by });
                        Audit.Add(db, actor, "Einkaufspreis", a, amount: cost, details: $"bei Lieferung von {supplierName} festgelegt");
                        a.PurchasePrice = cost;
                        a.Version++;
                        await db.SaveChangesAsync();
                    }
                }
                // Preis dieser Charge: vom Admin gesetzt, sonst vom Lieferanten gemeldet, sonst hinterlegter EK
                var booked = await _stock.BookAsync(articleId, MovementType.Wareneingang, r.Quantity ?? 0,
                    $"Lieferung von {supplierName} (Meldung #{r.Id})", by, unitCost: cost);
                if (!booked.Ok) return Result.Fail(booked.Error!);
                deliveredQty = r.Quantity ?? 0;
                break;
            }
        }

        await using (var db = _factory.CreateDbContext())
        {
            var req = await db.SupplierRequests.FirstAsync(x => x.Id == requestId);
            req.Status = SupplierRequestStatus.Approved;
            req.DecidedAt = DateTime.UtcNow;
            req.DecidedBy = actor;
            req.DecisionNote = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
            req.ArticleId = articleId;

            if (deliveredQty > 0)
            {
                var article = await db.Articles.AsNoTracking().FirstAsync(a => a.Id == articleId);
                var unit = article.PurchasePrice ?? 0;
                db.SupplierPayables.Add(new SupplierPayable
                {
                    SupplierId = r.SupplierId, RequestId = r.Id, ArticleId = articleId,
                    Description = $"{deliveredQty} × {article.Name}", Quantity = deliveredQty, UnitCost = unit,
                    Amount = unit * deliveredQty
                });
            }
            Audit.Add(db, actor, "Lieferanten-Meldung genehmigt",
                details: $"Meldung #{r.Id} von {supplierName} ({r.Type})" + (req.DecisionNote is null ? "" : $" – {req.DecisionNote}"));
            await db.SaveChangesAsync();
        }
        return Result.Success();
    }

    public async Task<Result> RejectAsync(int requestId, string? reason, string actor)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3) return Result.Fail("Bitte einen Grund angeben, damit der Lieferant Bescheid weiß.");
        await using var db = _factory.CreateDbContext();
        var r = await db.SupplierRequests.FirstOrDefaultAsync(x => x.Id == requestId);
        if (r is null) return Result.Fail("Meldung nicht gefunden.");
        if (r.Status != SupplierRequestStatus.Pending) return Result.Fail("Die Meldung wurde bereits bearbeitet.");
        r.Status = SupplierRequestStatus.Rejected;
        r.DecidedAt = DateTime.UtcNow;
        r.DecidedBy = actor;
        r.DecisionNote = reason.Length > 500 ? reason[..500] : reason;
        Audit.Add(db, actor, "Lieferanten-Meldung abgelehnt", details: $"Meldung #{r.Id}: {r.DecisionNote}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Markiert einen Posten (oder mit <paramref name="supplierId"/> alle offenen eines Lieferanten) als bezahlt.</summary>
    public async Task<Result<decimal>> MarkPaidAsync(int? payableId, int? supplierId, string? note, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.SupplierPayables.Where(p => !p.IsPaid);
        if (payableId is not null) q = q.Where(p => p.Id == payableId);
        else if (supplierId is not null) q = q.Where(p => p.SupplierId == supplierId);
        else return Result<decimal>.Fail("Nichts ausgewählt.");
        var list = await q.ToListAsync();
        if (list.Count == 0) return Result<decimal>.Fail("Es ist nichts offen.");
        var now = DateTime.UtcNow;
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        foreach (var p in list)
        {
            p.IsPaid = true; p.PaidAt = now; p.PaidBy = actor; p.PaidNote = note;
        }
        var sum = list.Sum(p => p.Amount);
        Audit.Add(db, actor, "Lieferant bezahlt", amount: sum,
            details: $"{list.Count} Posten" + (note is null ? "" : $" – {note}"));
        await db.SaveChangesAsync();
        return Result<decimal>.Success(sum);
    }
}

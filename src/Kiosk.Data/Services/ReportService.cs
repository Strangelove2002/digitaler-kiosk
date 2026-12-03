using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public enum ReportGranularity { Auto, Day, Week, Month }

/// <summary>Kennzahlen eines Artikels im Zeitraum.</summary>
public record ReportArticleRow(int ArticleId, string Name, string Category, int Quantity, decimal Revenue,
    decimal Cost, decimal GrossProfit, decimal? MarginPercent, int QuantityWithoutCost, decimal DiscountGiven,
    decimal LossBelowCost, int WriteOffQuantity, decimal WriteOff);

/// <summary>Aktuelle Kalkulation eines Artikels (unabhängig vom Zeitraum).</summary>
public record CalculationRow(int ArticleId, string Name, string Category, bool IsActive, decimal Price,
    decimal CurrentPrice, bool OnSale, decimal? PurchasePrice, decimal? Margin, decimal? MarginPercent, bool NegativeMargin);

/// <summary>Ein Abschnitt des Verlaufs (Tag, Woche oder Monat, in Ortszeit).</summary>
public record ReportBucket(DateTime StartLocal, string Label, decimal Revenue, decimal Cost, decimal GrossProfit, int Orders);

public record ProfitReport(DateTime FromUtc, DateTime ToUtc, ReportGranularity Granularity,
    decimal Revenue, decimal Cost, decimal GrossProfit, decimal? MarginPercent, decimal DiscountGiven,
    decimal LossBelowCost, decimal WriteOff, decimal NetResult, int Orders, int ItemsSold, int ItemsWithoutCost,
    decimal RevenueWithoutCost, List<ReportArticleRow> Articles, List<CalculationRow> Calculation,
    List<ReportBucket> Buckets, List<string> Notes, int ManualSales = 0);

/// <summary>Ein Verkauf: Bestellposition oder manueller Lager-Verkauf (OrderId = null).</summary>
internal record Sale(DateTime At, int? OrderId, int ArticleId, string Name, int Quantity, decimal UnitPrice,
    decimal LineTotal, decimal? UnitCost, decimal Discount);

/// <summary>
/// Gewinn-/Verlust-Auswertung. Grundlage sind die in den Bestellpositionen festgeschriebenen Preise
/// (Verkaufspreis und Einkaufspreis zum Verkaufszeitpunkt), nicht die heutigen Preise. Manuelle
/// Lager-Verkäufe (ohne Bestellung) zählen mit dem bei der Buchung gespeicherten Verkaufspreis mit.
/// Stornierte Bestellungen zählen nicht. Abschreibungen entstehen durch Schwund, Eigenverbrauch und
/// Inventurdifferenzen (bewertet mit dem Einkaufspreis zum Buchungszeitpunkt).
/// </summary>
public class ReportService
{
    private static readonly System.Globalization.CultureInfo De = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
    private static readonly MovementType[] WriteOffTypes = { MovementType.Schwund, MovementType.Eigenverbrauch, MovementType.Inventurkorrektur };

    private readonly IDbContextFactory<KioskDbContext> _factory;
    public ReportService(IDbContextFactory<KioskDbContext> factory) => _factory = factory;

    public static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : Math.Round(part / whole * 100m, 1, MidpointRounding.AwayFromZero);

    public async Task<ProfitReport> GetProfitReportAsync(DateTime fromUtc, DateTime toUtc, ReportGranularity granularity = ReportGranularity.Auto)
    {
        if (toUtc < fromUtc) (fromUtc, toUtc) = (toUtc, fromUtc);
        await using var db = _factory.CreateDbContext();

        var orders = await db.Orders.AsNoTracking().Include(o => o.Items)
            .Where(o => o.Status != OrderStatus.Storniert && o.CreatedAt >= fromUtc && o.CreatedAt <= toUtc)
            .ToListAsync();
        var movements = await db.StockMovements.AsNoTracking()
            .Where(m => m.CreatedAt >= fromUtc && m.CreatedAt <= toUtc)
            .ToListAsync();
        var articles = await db.Articles.AsNoTracking().Include(a => a.Category).ToListAsync();
        var byId = articles.ToDictionary(a => a.Id);

        // Verkäufe = Bestellpositionen + manuelle Lager-Verkäufe (ohne Bestellung)
        var sales = orders.SelectMany(o => o.Items.Select(i => new Sale(o.CreatedAt, o.Id, i.ArticleId, i.ArticleName,
            i.Quantity, i.UnitPrice, i.LineTotal, i.UnitCost, i.LineDiscount))).ToList();
        var manual = movements.Where(m => m.Type == MovementType.Verkauf && m.OrderId is null && m.Quantity < 0).ToList();
        var manualWithoutPrice = 0;
        foreach (var m in manual)
        {
            byId.TryGetValue(m.ArticleId, out var art);
            var price = m.UnitPrice ?? art?.Price ?? 0m;   // ältere Buchungen: heutiger regulärer Preis
            if (m.UnitPrice is null) manualWithoutPrice += -m.Quantity;
            sales.Add(new Sale(m.CreatedAt, null, m.ArticleId, art?.Name ?? $"Artikel {m.ArticleId}", -m.Quantity, price,
                price * -m.Quantity, m.UnitCost, 0m));
        }
        var manualQty = manual.Sum(m => -m.Quantity);

        // ---------- Summen ----------
        var revenue = sales.Sum(x => x.LineTotal);
        var known = sales.Where(x => x.UnitCost is not null).ToList();
        var cost = known.Sum(x => x.UnitCost!.Value * x.Quantity);
        var revenueKnown = known.Sum(x => x.LineTotal);
        var gross = revenueKnown - cost;
        var discount = sales.Sum(x => x.Discount);
        var lossBelowCost = known.Sum(x => Math.Max(0, x.UnitCost!.Value - x.UnitPrice) * x.Quantity);

        var writeOffMoves = movements.Where(m => WriteOffTypes.Contains(m.Type)).ToList();
        // Abgang (negative Menge) = Verlust, Inventur-Zugang (positive Menge) = Gewinn
        decimal WriteOffValue(StockMovement m) => m.UnitCost is null ? 0 : -m.Quantity * m.UnitCost.Value;
        var writeOff = writeOffMoves.Sum(m => WriteOffValue(m));

        var notes = new List<string>();
        var withoutCost = sales.Where(x => x.UnitCost is null).ToList();
        var revenueWithoutCost = withoutCost.Sum(x => x.LineTotal);
        if (withoutCost.Count > 0)
            notes.Add($"{withoutCost.Sum(x => x.Quantity)} verkaufte Stück ({revenueWithoutCost.ToString("0.00", De)} € Umsatz) hatten keinen Einkaufspreis " +
                      "und sind deshalb nicht im Rohgewinn enthalten. Einkaufspreise beim Artikel hinterlegen.");
        var writeOffWithoutCost = writeOffMoves.Where(m => m.UnitCost is null).Sum(m => Math.Abs(m.Quantity));
        if (writeOffWithoutCost > 0)
            notes.Add($"{writeOffWithoutCost} Stück Schwund/Eigenverbrauch/Inventurdifferenz ohne Einkaufspreis konnten nicht bewertet werden.");
        if (manualWithoutPrice > 0)
            notes.Add($"{manualWithoutPrice} Stück wurden vor dem Update manuell als „Verkauf“ gebucht. Dafür war kein Verkaufspreis gespeichert – " +
                      "sie sind mit dem heutigen regulären Preis im Umsatz enthalten.");

        // ---------- je Artikel ----------
        var articleIds = sales.Select(x => x.ArticleId).Concat(writeOffMoves.Select(m => m.ArticleId)).Distinct();
        var rows = articleIds.Select(id =>
        {
            var its = sales.Where(x => x.ArticleId == id).ToList();
            var kn = its.Where(i => i.UnitCost is not null).ToList();
            var rKnown = kn.Sum(i => i.LineTotal);
            var c = kn.Sum(i => i.UnitCost!.Value * i.Quantity);
            var wo = writeOffMoves.Where(m => m.ArticleId == id).ToList();
            byId.TryGetValue(id, out var art);
            return new ReportArticleRow(id, art?.Name ?? its.FirstOrDefault()?.Name ?? $"Artikel {id}",
                art?.Category?.Name ?? "", its.Sum(i => i.Quantity), its.Sum(i => i.LineTotal), c, rKnown - c,
                Percent(rKnown - c, rKnown), its.Where(i => i.UnitCost is null).Sum(i => i.Quantity),
                its.Sum(i => i.Discount), kn.Sum(i => Math.Max(0, i.UnitCost!.Value - i.UnitPrice) * i.Quantity),
                wo.Sum(m => -m.Quantity), wo.Sum(m => WriteOffValue(m)));
        }).OrderByDescending(r => r.GrossProfit).ThenByDescending(r => r.Revenue).ToList();

        // ---------- aktuelle Kalkulation ----------
        var now = DateTime.UtcNow;
        var calc = articles.Where(a => a.IsActive).OrderBy(a => a.Name).Select(a =>
        {
            var current = a.CurrentPrice(now);
            decimal? margin = a.PurchasePrice is null ? null : current - a.PurchasePrice.Value;
            return new CalculationRow(a.Id, a.Name, a.Category?.Name ?? "", a.IsActive, a.Price, current, a.IsOnSale(now),
                a.PurchasePrice, margin, margin is null ? null : Percent(margin.Value, current), margin < 0);
        }).ToList();
        var negative = calc.Where(c => c.NegativeMargin).ToList();
        if (negative.Count > 0)
            notes.Insert(0, $"Negative Marge: {string.Join(", ", negative.Select(c => c.Name))} wird aktuell unter dem Einkaufspreis verkauft.");

        // ---------- Verlauf ----------
        var gran = granularity == ReportGranularity.Auto ? AutoGranularity(fromUtc, toUtc) : granularity;
        var buckets = sales
            .GroupBy(x => BucketStart(KioskTime.ToLocal(x.At), gran))
            .ToDictionary(g => g.Key, g => g.ToList());
        var bucketList = new List<ReportBucket>();
        var startLocal = BucketStart(KioskTime.ToLocal(fromUtc), gran);
        var endLocal = KioskTime.ToLocal(toUtc);
        for (var b = startLocal; b <= endLocal && bucketList.Count < 400; b = Next(b, gran))
        {
            buckets.TryGetValue(b, out var its);
            its ??= new();
            var kn = its.Where(x => x.UnitCost is not null).ToList();
            var c = kn.Sum(x => x.UnitCost!.Value * x.Quantity);
            bucketList.Add(new ReportBucket(b, Label(b, gran), its.Sum(x => x.LineTotal), c,
                kn.Sum(x => x.LineTotal) - c, its.Where(x => x.OrderId is not null).Select(x => x.OrderId).Distinct().Count()));
        }

        return new ProfitReport(fromUtc, toUtc, gran, revenue, cost, gross, Percent(gross, revenueKnown), discount,
            lossBelowCost, writeOff, gross - writeOff, orders.Count, sales.Sum(x => x.Quantity),
            withoutCost.Sum(x => x.Quantity), revenueWithoutCost, rows, calc, bucketList, notes, manualQty);
    }

    /// <summary>Meistverkaufte Artikel (Stückzahl) im laufenden Monat (Ortszeit), höchstens 5 – für „Beliebt“ im Shop.</summary>
    public async Task<List<int>> GetBestsellerIdsAsync(int count = 5, DateTime? utcNow = null)
    {
        await using var db = _factory.CreateDbContext();
        var local = KioskTime.ToLocal(utcNow ?? DateTime.UtcNow);
        var since = KioskTime.ToUtc(new DateTime(local.Year, local.Month, 1));
        var rows = await (from i in db.OrderItems
                          join o in db.Orders on i.OrderId equals o.Id
                          join a in db.Articles on i.ArticleId equals a.Id
                          where o.CreatedAt >= since && o.Status != OrderStatus.Storniert && a.IsActive
                          select new { i.ArticleId, i.Quantity }).ToListAsync();
        return rows.GroupBy(r => r.ArticleId)
            .Select(g => (Id: g.Key, Qty: g.Sum(r => r.Quantity)))
            .OrderByDescending(x => x.Qty).ThenBy(x => x.Id)
            .Take(count).Select(x => x.Id).ToList();
    }

    // ---------- Hilfen für den Verlauf ----------
    private static ReportGranularity AutoGranularity(DateTime from, DateTime to)
    {
        var days = (to - from).TotalDays;
        return days <= 35 ? ReportGranularity.Day : days <= 190 ? ReportGranularity.Week : ReportGranularity.Month;
    }

    private static DateTime BucketStart(DateTime local, ReportGranularity g) => g switch
    {
        ReportGranularity.Month => new DateTime(local.Year, local.Month, 1),
        ReportGranularity.Week => local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7)),   // Montag
        _ => local.Date
    };

    private static DateTime Next(DateTime b, ReportGranularity g) => g switch
    {
        ReportGranularity.Month => b.AddMonths(1),
        ReportGranularity.Week => b.AddDays(7),
        _ => b.AddDays(1)
    };

    private static string Label(DateTime b, ReportGranularity g) => g switch
    {
        ReportGranularity.Month => b.ToString("MM.yyyy"),
        ReportGranularity.Week => $"KW {System.Globalization.ISOWeek.GetWeekOfYear(b)}",
        _ => b.ToString("dd.MM.")
    };
}

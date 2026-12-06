using System.Globalization;
using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record FavoriteRequest(bool Favorite);

/// <summary>Gewinn-/Verlust-Auswertung (nur Admin), Bestseller und Favoriten (angemeldete Nutzer, nur eigene).</summary>
internal static class ReportEndpoints
{
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static DateTime? ParseUtc(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static ReportGranularity ParseGranularity(string? g) => (g ?? "").ToLowerInvariant() switch
    {
        "day" => ReportGranularity.Day,
        "week" => ReportGranularity.Week,
        "month" => ReportGranularity.Month,
        _ => ReportGranularity.Auto
    };

    /// <summary>Standard: aktueller Monat in Ortszeit.</summary>
    private static (DateTime From, DateTime To) Range(string? from, string? to)
    {
        var f = ParseUtc(from);
        var t = ParseUtc(to);
        if (f is null)
        {
            var local = Kiosk.Core.KioskTime.ToLocal(DateTime.UtcNow);
            f = Kiosk.Core.KioskTime.ToUtc(new DateTime(local.Year, local.Month, 1));
        }
        return (f.Value, t ?? DateTime.UtcNow);
    }

    private static object ToDto(ProfitReport r) => new
    {
        fromUtc = DateTime.SpecifyKind(r.FromUtc, DateTimeKind.Utc),
        toUtc = DateTime.SpecifyKind(r.ToUtc, DateTimeKind.Utc),
        granularity = r.Granularity.ToString().ToLowerInvariant(),
        r.Revenue, r.Cost, r.GrossProfit, r.MarginPercent, r.DiscountGiven, r.LossBelowCost, r.WriteOff, r.NetResult,
        r.Orders, r.ItemsSold, r.ItemsWithoutCost, r.RevenueWithoutCost, r.ManualSales,
        articles = r.Articles, calculation = r.Calculation,
        buckets = r.Buckets.Select(b => new { start = b.StartLocal.ToString("yyyy-MM-dd"), b.Label, b.Revenue, b.Cost, b.GrossProfit, b.Orders }),
        r.Notes
    };

    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        admin.MapGet("/reports/profit", async (ReportService svc, string? from, string? to, string? granularity) =>
        {
            var (f, t) = Range(from, to);
            return Results.Ok(ToDto(await svc.GetProfitReportAsync(f, t, ParseGranularity(granularity))));
        });

        admin.MapGet("/export/profit.csv", async (ReportService svc, string? from, string? to) =>
        {
            var (f, t) = Range(from, to);
            var r = await svc.GetProfitReportAsync(f, t);
            var rows = new List<object?[]>
            {
                new object?[] { "Zeitraum", f, t },
                new object?[] { "Umsatz (EUR)", r.Revenue },
                new object?[] { "Wareneinsatz (EUR)", r.Cost },
                new object?[] { "Rohgewinn (EUR)", r.GrossProfit },
                new object?[] { "Marge (%)", r.MarginPercent },
                new object?[] { "Rabatte durch Angebote (EUR)", r.DiscountGiven },
                new object?[] { "Verlust durch Verkauf unter Einkaufspreis (EUR)", r.LossBelowCost },
                new object?[] { "Abschreibungen Schwund/Eigenverbrauch/Inventur (EUR)", r.WriteOff },
                new object?[] { "Ergebnis (EUR)", r.NetResult },
                new object?[] { "Bestellungen", r.Orders },
                new object?[] { "Verkaufte Stück", r.ItemsSold },
                new object?[] { "davon manuell im Lager verkauft", r.ManualSales },
                Array.Empty<object?>(),
                new object?[] { "Artikel", "Kategorie", "Stück", "Umsatz", "Wareneinsatz", "Rohgewinn", "Marge (%)",
                    "Stück ohne EK", "Rabatte", "Verlust unter EK", "Abschreibung Stück", "Abschreibung (EUR)" }
            };
            rows.AddRange(r.Articles.Select(a => new object?[] { a.Name, a.Category, a.Quantity, a.Revenue, a.Cost,
                a.GrossProfit, a.MarginPercent, a.QuantityWithoutCost, a.DiscountGiven, a.LossBelowCost, a.WriteOffQuantity, a.WriteOff }));
            rows.Add(Array.Empty<object?>());
            rows.Add(new object?[] { "Verlauf", "Umsatz", "Wareneinsatz", "Rohgewinn", "Bestellungen" });
            rows.AddRange(r.Buckets.Select(b => new object?[] { b.Label, b.Revenue, b.Cost, b.GrossProfit, b.Orders }));
            rows.Add(Array.Empty<object?>());
            rows.Add(new object?[] { "Kalkulation (aktuell)", "Kategorie", "Verkaufspreis", "Einkaufspreis", "Marge", "Marge (%)", "Angebot", "Negativ" });
            rows.AddRange(r.Calculation.Select(c => new object?[] { c.Name, c.Category, c.CurrentPrice, c.PurchasePrice, c.Margin,
                c.MarginPercent, c.OnSale, c.NegativeMargin }));
            return Csv.File($"gewinn-verlust-{Csv.Stamp()}.csv", rows);
        });

        var user = app.MapGroup("/api").RequireAuthorization();

        user.MapGet("/articles/bestsellers", async (ReportService svc) => Results.Ok(await svc.GetBestsellerIdsAsync()));

        user.MapGet("/favorites", async (FavoriteService svc, HttpContext ctx) => Results.Ok(await svc.ListAsync(UserId(ctx))));

        user.MapPut("/favorites/{articleId:int}", async (int articleId, FavoriteRequest r, FavoriteService svc, HttpContext ctx) =>
            await svc.SetAsync(UserId(ctx), articleId, r.Favorite)
                ? Results.Ok(new { articleId, favorite = r.Favorite })
                : Results.Json(new ErrorResponse("Artikel nicht gefunden."), statusCode: StatusCodes.Status404NotFound));
    }
}

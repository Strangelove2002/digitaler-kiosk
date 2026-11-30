using System.Globalization;
using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record DebtItemDto(string Kind, int Id, DateTime Date, string Description, decimal Amount, decimal Paid, decimal Rest, string? OrderStatus);
public record PaymentDto(int Id, DateTime Date, decimal Amount, string Method, string MethodText, string? Note,
    string RecordedBy, bool IsReversed, string? ReversalReason, string? ReversedBy);
public record DebtAccountDto(int UserId, string Username, string DisplayName, bool IsLocked, decimal? CreditLimit,
    decimal Balance, decimal Credit, DateTime? OldestOpen, DateTime? LastPayment, bool Overdue, bool HighDebt,
    int ReminderDays, List<DebtItemDto> Items, List<PaymentDto> Payments);
public record DebtSummaryDto(int UserId, string Username, string DisplayName, bool IsLocked, decimal? CreditLimit,
    decimal Balance, int OpenItems, DateTime? OldestOpen, DateTime? LastPayment, bool Overdue, bool HighDebt);
public record CashbookEntryDto(int Id, DateTime Date, string Username, string DisplayName, decimal Amount, string Method,
    string MethodText, string? Note, string RecordedBy, bool IsReversed, string? ReversalReason);
public record CashbookDto(List<CashbookEntryDto> Entries, Dictionary<string, decimal> ByMethod, decimal Income, decimal Credits);

public record PaymentRequest(decimal Amount, PaymentMethod Method, string? Note);
public record MarkPaidRequest(PaymentMethod Method);
public record ChargeRequest(decimal Amount, string? Reason);
public record ReasonRequest(string? Reason);
public record LimitRequest(decimal? Limit);
public record EntryLine(int ArticleId, int Quantity);
public record EntryRequest(List<EntryLine>? Lines);

/// <summary>
/// Schulden und Zahlungen. Nutzer sehen ausschließlich ihr eigenes Konto (die Nutzer-ID kommt aus dem
/// Anmelde-Cookie, nie aus der Anfrage). Alles Weitere nur für die Rolle Admin.
/// </summary>
internal static class DebtEndpoints
{
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "admin";
    private static DateTime U(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? U(DateTime? d) => d is null ? null : U(d.Value);
    private static DateTime? ParseUtc(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    private static IResult Fail(string? message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(message ?? "Das hat leider nicht geklappt."), statusCode: status);

    private static DebtAccountDto ToDto(DebtAccount a) => new(
        a.UserId, a.Username, a.DisplayName, a.IsLocked, a.CreditLimit, a.Balance, a.Credit, U(a.OldestOpen), U(a.LastPayment),
        a.Overdue, a.HighDebt, DebtService.ReminderDays,
        a.Items.Select(i => new DebtItemDto(i.Kind, i.Id, U(i.Date), i.Description, i.Amount, i.Paid, i.Rest, i.OrderStatus)).ToList(),
        a.Payments.Select(p => new PaymentDto(p.Id, U(p.Date), p.Amount, p.Method.ToString(), DebtService.MethodText(p.Method),
            p.Note, p.RecordedBy, p.IsReversed, p.ReversalReason, p.ReversedBy)).ToList());

    public static void Map(WebApplication app)
    {
        // ---------- Nutzer: nur das eigene Konto ----------
        app.MapGet("/api/debts/me", async (DebtService debts, HttpContext ctx) =>
        {
            var a = await debts.GetAccountAsync(UserId(ctx));
            return a is null ? Fail("Benutzer nicht gefunden.", 404) : Results.Ok(ToDto(a));
        }).RequireAuthorization();

        // ---------- Admin ----------
        var g = app.MapGroup("/api/admin").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        g.MapGet("/debts", async (DebtService debts) =>
            Results.Ok((await debts.GetOverviewAsync()).Select(s => new DebtSummaryDto(s.UserId, s.Username, s.DisplayName,
                s.IsLocked, s.CreditLimit, s.Balance, s.OpenItems, U(s.OldestOpen), U(s.LastPayment), s.Overdue, s.HighDebt)).ToList()));

        g.MapGet("/debts/{userId:int}", async (int userId, DebtService debts) =>
        {
            var a = await debts.GetAccountAsync(userId);
            return a is null ? Fail("Benutzer nicht gefunden.", 404) : Results.Ok(ToDto(a));
        });

        g.MapPost("/debts/{userId:int}/payments", async (int userId, PaymentRequest r, DebtService debts, HttpContext ctx) =>
        {
            var res = await debts.RecordPaymentAsync(userId, r.Amount, r.Method, r.Note, Actor(ctx));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        });

        g.MapPost("/debts/{userId:int}/items/{kind}/{id:int}/paid", async (int userId, string kind, int id, MarkPaidRequest r,
            DebtService debts, HttpContext ctx) =>
        {
            var res = await debts.MarkItemPaidAsync(userId, kind, id, r.Method, Actor(ctx));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        });

        // Artikel-Entnahme für einen Nutzer eintragen (Bestand wird abgebucht, Betrag steht offen)
        g.MapPost("/debts/{userId:int}/orders", async (int userId, EntryRequest r, OrderService orders, HttpContext ctx) =>
        {
            var lines = r.Lines ?? new List<EntryLine>();
            if (lines.Count == 0 || lines.Count > 100) return Fail("Bitte mindestens einen Artikel wählen.");
            if (lines.Any(l => l.Quantity <= 0 || l.Quantity > 1000)) return Fail("Ungültige Menge.");
            var res = await orders.PlaceOrderForUserAsync(userId, lines.Select(l => new CartLine(l.ArticleId, l.Quantity)), Actor(ctx));
            if (!res.Ok) return Fail(res.Error);
            // Ware ist bereits übergeben
            await orders.UpdateStatusAsync(res.Value!.Id, OrderStatus.Erledigt, Actor(ctx));
            return Results.Ok(new { id = res.Value.Id, total = res.Value.Total });
        });

        g.MapPost("/debts/{userId:int}/pay-all", async (int userId, PaymentRequest r, DebtService debts, HttpContext ctx) =>
        {
            var res = await debts.PayAllAsync(userId, r.Method, r.Note, Actor(ctx));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id, amount = res.Value.Amount }) : Fail(res.Error);
        });

        g.MapPost("/debts/{userId:int}/charges", async (int userId, ChargeRequest r, DebtService debts, HttpContext ctx) =>
        {
            var res = await debts.AddChargeAsync(userId, r.Amount, r.Reason, Actor(ctx));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        });

        g.MapPost("/debts/{userId:int}/limit", async (int userId, LimitRequest r, DebtService debts, HttpContext ctx) =>
        {
            var res = await debts.SetCreditLimitAsync(userId, r.Limit, Actor(ctx));
            return res.Ok ? Results.Ok(new { ok = true }) : Fail(res.Error);
        });

        g.MapPost("/payments/{id:int}/reverse", async (int id, ReasonRequest r, DebtService debts, HttpContext ctx) =>
        {
            var res = await debts.ReversePaymentAsync(id, r.Reason, Actor(ctx));
            return res.Ok ? Results.Ok(new { ok = true }) : Fail(res.Error);
        });

        // Kassenbuch / Tagesabschluss
        g.MapGet("/cashbook", async (DebtService debts, string? from, string? to) =>
            Results.Ok(BuildCashbook(await debts.GetPaymentsAsync(ParseUtc(from), ParseUtc(to)))));

        // ---------- Exporte (CSV für Excel) ----------
        g.MapGet("/export/debts.csv", async (DebtService debts) =>
        {
            var rows = new List<object?[]>
            {
                new object?[] { "Benutzer", "Name", "Offen (EUR)", "Offene Posten", "Ältester offener Posten", "Letzte Zahlung", "Limit (EUR)", "Gesperrt", "Hinweis" }
            };
            rows.AddRange((await debts.GetOverviewAsync()).OrderByDescending(s => s.Balance).Select(s => new object?[]
            {
                s.Username, s.DisplayName, s.Balance, s.OpenItems, s.OldestOpen, s.LastPayment, s.CreditLimit, s.IsLocked,
                s.Overdue ? $"älter als {DebtService.ReminderDays} Tage" : s.HighDebt ? "hoher Betrag" : ""
            }));
            return Csv.File($"offene-zahlungen-{Csv.Stamp()}.csv", rows);
        });

        g.MapGet("/export/debts/{userId:int}", async (int userId, DebtService debts) =>
        {
            var a = await debts.GetAccountAsync(userId);
            if (a is null) return Fail("Benutzer nicht gefunden.", 404);
            var rows = new List<object?[]>
            {
                new object?[] { "Konto", a.Username, a.DisplayName },
                new object?[] { "Offen (EUR)", a.Balance },
                new object?[] { "Guthaben (EUR)", a.Credit },
                Array.Empty<object?>(),
                new object?[] { "Posten", "Nr.", "Datum", "Beschreibung", "Betrag", "Bezahlt", "Rest" }
            };
            rows.AddRange(a.Items.Select(i => new object?[]
                { i.Kind == "order" ? "Bestellung" : "Nachbelastung", i.Id, i.Date, i.Description, i.Amount, i.Paid, i.Rest }));
            rows.Add(Array.Empty<object?>());
            rows.Add(new object?[] { "Zahlung", "Nr.", "Datum", "Methode", "Betrag", "Notiz", "Erfasst von", "Storniert", "Storno-Grund" });
            rows.AddRange(a.Payments.Select(p => new object?[]
                { "Zahlung", p.Id, p.Date, DebtService.MethodText(p.Method), p.Amount, p.Note, p.RecordedBy, p.IsReversed, p.ReversalReason }));
            return Csv.File($"offene-zahlungen-{a.Username}-{Csv.Stamp()}.csv", rows);
        });

        g.MapGet("/export/payments.csv", async (DebtService debts, string? from, string? to) =>
        {
            var book = BuildCashbook(await debts.GetPaymentsAsync(ParseUtc(from), ParseUtc(to)));
            var rows = new List<object?[]>
            {
                new object?[] { "Nr.", "Datum", "Benutzer", "Name", "Methode", "Betrag (EUR)", "Notiz", "Erfasst von", "Storniert", "Storno-Grund" }
            };
            rows.AddRange(book.Entries.Select(e => new object?[]
                { e.Id, e.Date, e.Username, e.DisplayName, e.MethodText, e.Amount, e.Note, e.RecordedBy, e.IsReversed, e.ReversalReason }));
            rows.Add(Array.Empty<object?>());
            foreach (var (method, sum) in book.ByMethod) rows.Add(new object?[] { "Summe", method, null, null, null, sum });
            rows.Add(new object?[] { "Einnahmen gesamt", null, null, null, null, book.Income });
            return Csv.File($"kassenbuch-{Csv.Stamp()}.csv", rows);
        });
    }

    private static CashbookDto BuildCashbook(List<(Payment Payment, string Username, string DisplayName)> list)
    {
        var entries = list.Select(x => new CashbookEntryDto(x.Payment.Id, U(x.Payment.CreatedAt), x.Username, x.DisplayName,
            x.Payment.Amount, x.Payment.Method.ToString(), DebtService.MethodText(x.Payment.Method), x.Payment.Note,
            x.Payment.RecordedBy, x.Payment.IsReversed, x.Payment.ReversalReason)).ToList();
        var active = list.Where(x => !x.Payment.IsReversed).ToList();
        var byMethod = active.GroupBy(x => DebtService.MethodText(x.Payment.Method))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Payment.Amount));
        var income = active.Where(x => x.Payment.Method != PaymentMethod.Gutschrift).Sum(x => x.Payment.Amount);
        var credits = active.Where(x => x.Payment.Method == PaymentMethod.Gutschrift).Sum(x => x.Payment.Amount);
        return new CashbookDto(entries, byMethod, income, credits);
    }
}

using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

/// <summary>Ein offener oder bezahlter Posten: Bestellung oder Nachbelastung.</summary>
public record DebtItem(string Kind, int Id, DateTime Date, string Description, decimal Amount, decimal Paid, decimal Rest, string? OrderStatus);

public record PaymentInfo(int Id, DateTime Date, decimal Amount, PaymentMethod Method, string? Note, string RecordedBy,
    bool IsReversed, string? ReversalReason, string? ReversedBy);

/// <summary>Schuldenkonto eines Nutzers. Balance &gt; 0 = offen, &lt; 0 = Guthaben.</summary>
public record DebtAccount(int UserId, string Username, string DisplayName, bool IsLocked, decimal? CreditLimit,
    decimal Balance, decimal Credit, DateTime? OldestOpen, DateTime? LastPayment, bool Overdue, bool HighDebt,
    List<DebtItem> Items, List<PaymentInfo> Payments);

public record DebtSummary(int UserId, string Username, string DisplayName, bool IsLocked, decimal? CreditLimit,
    decimal Balance, int OpenItems, DateTime? OldestOpen, DateTime? LastPayment, bool Overdue, bool HighDebt);

public class DebtService
{
    /// <summary>Hinweis, wenn der älteste offene Posten älter ist als so viele Tage.</summary>
    public const int ReminderDays = 30;
    /// <summary>Hinweis ab diesem offenen Betrag.</summary>
    public const decimal ReminderAmount = 20m;
    private const decimal MaxAmount = 100_000m;

    private readonly IDbContextFactory<KioskDbContext> _factory;
    public DebtService(IDbContextFactory<KioskDbContext> factory) => _factory = factory;

    // =================================================================
    // Lesen
    // =================================================================
    public async Task<DebtAccount?> GetAccountAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return null;
        var data = await LoadAsync(db, userId);
        return Build(user, data, withDetails: true);
    }

    public async Task<List<DebtSummary>> GetOverviewAsync()
    {
        await using var db = _factory.CreateDbContext();
        var users = await db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync();
        var data = await LoadAsync(db, null);
        return users.Select(u =>
        {
            var a = Build(u, data.For(u.Id), withDetails: true);
            return new DebtSummary(a.UserId, a.Username, a.DisplayName, a.IsLocked, a.CreditLimit, a.Balance,
                a.Items.Count(i => i.Rest > 0), a.OldestOpen, a.LastPayment, a.Overdue, a.HighDebt);
        }).ToList();
    }

    /// <summary>Zahlungseingänge im Zeitraum (Kassenbuch / Tagesabschluss).</summary>
    public async Task<List<(Payment Payment, string Username, string DisplayName)>> GetPaymentsAsync(DateTime? fromUtc, DateTime? toUtc)
    {
        await using var db = _factory.CreateDbContext();
        var q = from p in db.Payments.AsNoTracking()
                join u in db.Users.AsNoTracking() on p.UserId equals u.Id
                select new { p, u.Username, u.DisplayName };
        if (fromUtc is not null) q = q.Where(x => x.p.CreatedAt >= fromUtc);
        if (toUtc is not null) q = q.Where(x => x.p.CreatedAt <= toUtc);
        var list = await q.OrderByDescending(x => x.p.CreatedAt).ThenByDescending(x => x.p.Id).Take(2000).ToListAsync();
        return list.Select(x => (x.p, x.Username, x.DisplayName)).ToList();
    }

    /// <summary>Schuldenstand eines Nutzers (für die Bestellsperre bei Limit).</summary>
    internal static async Task<decimal> BalanceAsync(KioskDbContext db, int userId)
    {
        var orders = await db.Orders.Where(o => o.UserId == userId && o.Status != OrderStatus.Storniert).Select(o => o.Total).ToListAsync();
        var adjustments = await db.DebtAdjustments.Where(a => a.UserId == userId).Select(a => a.Amount).ToListAsync();
        var payments = await db.Payments.Where(p => p.UserId == userId && !p.IsReversed).Select(p => p.Amount).ToListAsync();
        return orders.Sum() + adjustments.Sum() - payments.Sum();
    }

    /// <summary>Bezahlter Anteil je Bestellung (für die Statusanzeige „bezahlt/offen“).</summary>
    public async Task<Dictionary<int, decimal>> GetPaidByOrderAsync(IEnumerable<int> orderIds)
    {
        var ids = orderIds.Distinct().ToList();
        if (ids.Count == 0) return new();
        await using var db = _factory.CreateDbContext();
        var rows = await (from a in db.PaymentAllocations
                          join p in db.Payments on a.PaymentId equals p.Id
                          where a.OrderId != null && ids.Contains(a.OrderId.Value) && !p.IsReversed
                          select new { OrderId = a.OrderId!.Value, a.Amount }).ToListAsync();
        return rows.GroupBy(r => r.OrderId).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
    }

    // =================================================================
    // Schreiben (alles mit Audit-Eintrag)
    // =================================================================
    public async Task<Result<Payment>> RecordPaymentAsync(int userId, decimal amount, PaymentMethod method, string? note,
        string actor, string? targetKind = null, int? targetId = null)
    {
        amount = Math.Round(amount, 2);
        if (amount <= 0) return Result<Payment>.Fail("Der Betrag muss größer als 0 sein.");
        if (amount > MaxAmount) return Result<Payment>.Fail("Der Betrag ist unrealistisch hoch.");
        if (!Enum.IsDefined(method)) return Result<Payment>.Fail("Unbekannte Zahlungsart.");
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (method == PaymentMethod.Gutschrift && (note is null || note.Length < 3))
            return Result<Payment>.Fail("Für eine Gutschrift ist eine Begründung Pflicht.");
        if (note is { Length: > 500 }) return Result<Payment>.Fail("Die Notiz ist zu lang (max. 500 Zeichen).");

        await using var db = _factory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return Result<Payment>.Fail("Benutzer nicht gefunden.");

        var payment = new Payment { UserId = userId, Amount = amount, Method = method, Note = note, RecordedBy = actor };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Gezielt einem Posten zuordnen („als bezahlt markieren“), Rest automatisch auf die ältesten Posten
        if (targetKind is not null && targetId is not null)
        {
            var data = await LoadAsync(db, userId);
            var item = Compute(data).Items.FirstOrDefault(i => i.Kind == targetKind && i.Id == targetId);
            if (item is null) return Result<Payment>.Fail("Der Posten wurde nicht gefunden.");
            var share = Math.Min(item.Rest, amount);
            if (share > 0)
            {
                db.PaymentAllocations.Add(new PaymentAllocation
                {
                    PaymentId = payment.Id, Amount = share,
                    OrderId = targetKind == "order" ? targetId : null,
                    AdjustmentId = targetKind == "adjustment" ? targetId : null
                });
                await db.SaveChangesAsync();
            }
        }
        await AllocateAsync(db, userId);

        var label = method == PaymentMethod.Gutschrift ? "Gutschrift" : "Zahlung";
        Audit.Add(db, actor, label, amount: amount,
            details: $"{user.Username}: {MethodText(method)}" + (note is null ? "" : $" – {note}") +
                     (targetKind is null ? "" : $" (für {(targetKind == "order" ? "Bestellung" : "Nachbelastung")} #{targetId})"));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Result<Payment>.Success(payment);
    }

    /// <summary>Begleicht den kompletten offenen Betrag eines Nutzers mit einer Zahlung.</summary>
    public async Task<Result<Payment>> PayAllAsync(int userId, PaymentMethod method, string? note, string actor)
    {
        var account = await GetAccountAsync(userId);
        if (account is null) return Result<Payment>.Fail("Benutzer nicht gefunden.");
        if (account.Balance <= 0) return Result<Payment>.Fail("Es ist nichts offen.");
        return await RecordPaymentAsync(userId, account.Balance, method,
            string.IsNullOrWhiteSpace(note) ? "Alles bezahlt" : note, actor);
    }

    /// <summary>Begleicht genau den offenen Rest eines Postens.</summary>
    public async Task<Result<Payment>> MarkItemPaidAsync(int userId, string kind, int id, PaymentMethod method, string actor)
    {
        if (kind is not ("order" or "adjustment")) return Result<Payment>.Fail("Unbekannte Postenart.");
        var account = await GetAccountAsync(userId);
        var item = account?.Items.FirstOrDefault(i => i.Kind == kind && i.Id == id);
        if (item is null) return Result<Payment>.Fail("Der Posten wurde nicht gefunden.");
        if (item.Rest <= 0) return Result<Payment>.Fail("Dieser Posten ist bereits bezahlt.");
        return await RecordPaymentAsync(userId, item.Rest, method, "Posten als bezahlt markiert", actor, kind, id);
    }

    public async Task<Result<DebtAdjustment>> AddChargeAsync(int userId, decimal amount, string? reason, string actor)
    {
        amount = Math.Round(amount, 2);
        reason = reason?.Trim();
        if (amount <= 0) return Result<DebtAdjustment>.Fail("Der Betrag muss größer als 0 sein.");
        if (amount > MaxAmount) return Result<DebtAdjustment>.Fail("Der Betrag ist unrealistisch hoch.");
        if (string.IsNullOrEmpty(reason) || reason.Length < 3) return Result<DebtAdjustment>.Fail("Bitte eine Begründung angeben.");
        if (reason.Length > 500) return Result<DebtAdjustment>.Fail("Die Begründung ist zu lang (max. 500 Zeichen).");

        await using var db = _factory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return Result<DebtAdjustment>.Fail("Benutzer nicht gefunden.");
        var adj = new DebtAdjustment { UserId = userId, Amount = amount, Reason = reason, Actor = actor };
        db.DebtAdjustments.Add(adj);
        await db.SaveChangesAsync();
        await AllocateAsync(db, userId);   // vorhandenes Guthaben wird verrechnet
        Audit.Add(db, actor, "Nachbelastung", amount: amount, details: $"{user.Username}: {reason}");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Result<DebtAdjustment>.Success(adj);
    }

    public async Task<Result> ReversePaymentAsync(int paymentId, string? reason, string actor)
    {
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < 3) return Result.Fail("Bitte eine Begründung angeben.");
        await using var db = _factory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == paymentId);
        if (p is null) return Result.Fail("Zahlung nicht gefunden.");
        if (p.IsReversed) return Result.Fail("Diese Zahlung ist bereits storniert.");
        var user = await db.Users.FirstAsync(u => u.Id == p.UserId);

        p.IsReversed = true;
        p.ReversedAt = DateTime.UtcNow;
        p.ReversedBy = actor;
        p.ReversalReason = reason.Length > 500 ? reason[..500] : reason;
        db.PaymentAllocations.RemoveRange(db.PaymentAllocations.Where(a => a.PaymentId == p.Id));
        await db.SaveChangesAsync();
        await AllocateAsync(db, p.UserId);
        Audit.Add(db, actor, "Zahlung storniert", amount: p.Amount,
            details: $"{user.Username}: Zahlung #{p.Id} ({MethodText(p.Method)}) – {reason}");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Result.Success();
    }

    public async Task<Result> SetCreditLimitAsync(int userId, decimal? limit, string actor)
    {
        if (limit is not null) limit = Math.Round(limit.Value, 2);
        if (limit is < 0 or > MaxAmount) return Result.Fail("Bitte ein Limit zwischen 0 und 100.000 € angeben (leer = kein Limit).");
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        var old = u.CreditLimit;
        u.CreditLimit = limit;
        Audit.Add(db, actor, "Limit offene Zahlungen", amount: limit,
            details: $"{u.Username}: {(old is null ? "kein Limit" : $"{old:0.00}")} → {(limit is null ? "kein Limit" : $"{limit:0.00}")}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public static string MethodText(PaymentMethod m) => m switch
    {
        PaymentMethod.Bar => "Bar",
        PaymentMethod.Ueberweisung => "Überweisung",
        PaymentMethod.PayPal => "PayPal",
        PaymentMethod.Karte => "Karte",
        PaymentMethod.Gutschrift => "Gutschrift",
        _ => "Sonstiges"
    };

    // =================================================================
    // Verrechnung
    // =================================================================
    /// <summary>
    /// Verteilt noch nicht zugeordnete Zahlungsbeträge auf offene Posten, älteste zuerst.
    /// Vorher muss alles gespeichert sein (die Abfrage sieht nur gespeicherte Daten).
    /// </summary>
    internal static async Task AllocateAsync(KioskDbContext db, int userId)
    {
        var data = await LoadAsync(db, userId);
        var paidPerItem = new Dictionary<(string, int), decimal>();
        foreach (var a in data.Allocations)
        {
            var key = a.OrderId is not null ? ("order", a.OrderId.Value) : ("adjustment", a.AdjustmentId!.Value);
            paidPerItem[key] = paidPerItem.GetValueOrDefault(key) + a.Amount;
        }
        var items = Items(data)
            .Select(i => (i.Kind, i.Id, Open: i.Amount - paidPerItem.GetValueOrDefault((i.Kind, i.Id))))
            .ToList();

        foreach (var p in data.Payments.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id))
        {
            var available = p.Amount - data.Allocations.Where(a => a.PaymentId == p.Id).Sum(a => a.Amount);
            for (var k = 0; k < items.Count && available > 0; k++)
            {
                if (items[k].Open <= 0) continue;
                var share = Math.Min(items[k].Open, available);
                db.PaymentAllocations.Add(new PaymentAllocation
                {
                    PaymentId = p.Id, Amount = share,
                    OrderId = items[k].Kind == "order" ? items[k].Id : null,
                    AdjustmentId = items[k].Kind == "adjustment" ? items[k].Id : null
                });
                items[k] = (items[k].Kind, items[k].Id, items[k].Open - share);
                available -= share;
            }
        }
        await db.SaveChangesAsync();
    }

    // ---------- interne Berechnung ----------
    private sealed record OrderRow(int Id, int UserId, DateTime CreatedAt, decimal Total, OrderStatus Status, string Description);
    private sealed record Data(List<OrderRow> Orders, List<DebtAdjustment> Adjustments, List<Payment> Payments,
        List<Payment> ReversedPayments, List<PaymentAllocation> Allocations)
    {
        public Data For(int userId)
        {
            var pay = Payments.Where(p => p.UserId == userId).ToList();
            var ids = pay.Select(p => p.Id).ToHashSet();
            return new Data(Orders.Where(o => o.UserId == userId).ToList(), Adjustments.Where(a => a.UserId == userId).ToList(),
                pay, ReversedPayments.Where(p => p.UserId == userId).ToList(), Allocations.Where(a => ids.Contains(a.PaymentId)).ToList());
        }
    }

    private static async Task<Data> LoadAsync(KioskDbContext db, int? userId)
    {
        var oq = db.Orders.AsNoTracking().Include(o => o.Items).Where(o => o.Status != OrderStatus.Storniert);
        var aq = db.DebtAdjustments.AsNoTracking();
        var pq = db.Payments.AsNoTracking();
        if (userId is not null)
        {
            oq = oq.Where(o => o.UserId == userId);
            aq = aq.Where(a => a.UserId == userId);
            pq = pq.Where(p => p.UserId == userId);
        }
        var orders = (await oq.ToListAsync()).Select(o => new OrderRow(o.Id, o.UserId, o.CreatedAt, o.Total, o.Status,
            Describe(o.Items))).ToList();
        var allPayments = await pq.ToListAsync();
        var active = allPayments.Where(p => !p.IsReversed).ToList();
        var ids = active.Select(p => p.Id).ToList();
        var allocations = await db.PaymentAllocations.AsNoTracking().Where(a => ids.Contains(a.PaymentId)).ToListAsync();
        return new Data(orders, await aq.ToListAsync(), active, allPayments.Where(p => p.IsReversed).ToList(), allocations);
    }

    private static string Describe(IEnumerable<OrderItem> items)
    {
        var text = string.Join(", ", items.Select(i => $"{i.Quantity}× {i.ArticleName}"));
        return text.Length > 120 ? text[..117] + "…" : text;
    }

    private static IEnumerable<(string Kind, int Id, DateTime Date, decimal Amount, string Description, string? Status)> Items(Data d) =>
        d.Orders.Select(o => ("order", o.Id, o.CreatedAt, o.Total, o.Description, (string?)o.Status.ToString()))
            .Concat(d.Adjustments.Select(a => ("adjustment", a.Id, a.CreatedAt, a.Amount, "Nachbelastung: " + a.Reason, (string?)null)))
            .Where(i => i.Item4 > 0)
            .OrderBy(i => i.Item3).ThenBy(i => i.Item1).ThenBy(i => i.Item2);

    private static (List<DebtItem> Items, decimal Balance, decimal Credit) Compute(Data d)
    {
        var paid = new Dictionary<(string, int), decimal>();
        foreach (var a in d.Allocations)
        {
            var key = a.OrderId is not null ? ("order", a.OrderId.Value) : ("adjustment", a.AdjustmentId!.Value);
            paid[key] = paid.GetValueOrDefault(key) + a.Amount;
        }
        var items = Items(d).Select(i =>
        {
            var p = Math.Min(paid.GetValueOrDefault((i.Kind, i.Id)), i.Amount);
            return new DebtItem(i.Kind, i.Id, i.Date, i.Description, i.Amount, p, i.Amount - p, i.Status);
        }).ToList();
        var total = items.Sum(i => i.Amount);
        var payments = d.Payments.Sum(p => p.Amount);
        var unallocated = payments - d.Allocations.Sum(a => a.Amount);
        return (items, total - payments, Math.Max(0, unallocated));
    }

    private static DebtAccount Build(User u, Data d, bool withDetails)
    {
        var (items, balance, credit) = Compute(d);
        DateTime? oldest = items.Where(i => i.Rest > 0).Select(i => (DateTime?)i.Date).Min();
        DateTime? last = d.Payments.Where(p => p.Method != PaymentMethod.Gutschrift).Select(p => (DateTime?)p.CreatedAt).Max();
        var overdue = oldest is not null && oldest < DateTime.UtcNow.AddDays(-ReminderDays);
        var payments = d.Payments.Concat(d.ReversedPayments).OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
            .Select(p => new PaymentInfo(p.Id, p.CreatedAt, p.Amount, p.Method, p.Note, p.RecordedBy, p.IsReversed, p.ReversalReason, p.ReversedBy))
            .ToList();
        return new DebtAccount(u.Id, u.Username, u.DisplayName, u.IsLocked, u.CreditLimit, balance, credit, oldest, last,
            overdue, balance >= ReminderAmount,
            withDetails ? items.OrderByDescending(i => i.Date).ToList() : new(), withDetails ? payments : new());
    }
}

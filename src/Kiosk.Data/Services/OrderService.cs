using Kiosk.Core;
using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public record CartLine(int ArticleId, int Quantity);

public class OrderService
{
    private readonly IDbContextFactory<KioskDbContext> _factory;
    private readonly KioskOptions _options;

    public OrderService(IDbContextFactory<KioskDbContext> factory, KioskOptions options)
    {
        _factory = factory;
        _options = options;
    }

    // Erlaubte Statusübergänge
    private static readonly Dictionary<OrderStatus, OrderStatus[]> Transitions = new()
    {
        [OrderStatus.Neu] = new[] { OrderStatus.InBearbeitung, OrderStatus.Erledigt, OrderStatus.Storniert },
        [OrderStatus.InBearbeitung] = new[] { OrderStatus.Erledigt, OrderStatus.Storniert },
        [OrderStatus.Erledigt] = Array.Empty<OrderStatus>(),
        [OrderStatus.Storniert] = Array.Empty<OrderStatus>()
    };

    /// <summary>
    /// Nimmt eine Bestellung an. Preise und Bestand werden serverseitig geprüft und berechnet,
    /// die Werte aus dem Browser dienen nur als Wunsch (Artikel + Menge). Alles läuft in einer Transaktion.
    /// </summary>
    public Task<Result<Order>> PlaceOrderAsync(int userId, IEnumerable<CartLine> lines) =>
        PlaceAsync(userId, lines, null);

    /// <summary>
    /// Admin trägt eine Entnahme für einen Nutzer ein (z. B. „hat 2 Cola genommen“). Bestand wird abgebucht,
    /// der Betrag steht offen beim Nutzer. Das Limit gilt hier nicht, der Admin entscheidet bewusst.
    /// </summary>
    public Task<Result<Order>> PlaceOrderForUserAsync(int userId, IEnumerable<CartLine> lines, string actor) =>
        PlaceAsync(userId, lines, actor);

    private async Task<Result<Order>> PlaceAsync(int userId, IEnumerable<CartLine> lines, string? onBehalfOf)
    {
        var merged = lines.GroupBy(l => l.ArticleId)
            .Select(g => new CartLine(g.Key, g.Sum(x => x.Quantity))).ToList();
        if (merged.Count == 0) return Result<Order>.Fail("Der Warenkorb ist leer.");
        if (merged.Any(l => l.Quantity <= 0)) return Result<Order>.Fail("Alle Mengen müssen größer als 0 sein.");

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try { return await TryPlaceAsync(userId, merged, onBehalfOf); }
            catch (DbUpdateConcurrencyException) { /* Bestand wurde parallel geändert: neu prüfen */ }
        }
        return Result<Order>.Fail("Der Bestand hat sich gerade geändert. Bitte erneut versuchen.");
    }

    private async Task<Result<Order>> TryPlaceAsync(int userId, List<CartLine> lines, string? onBehalfOf)
    {
        await using var db = _factory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user is null) return Result<Order>.Fail("Benutzer nicht gefunden.");
        if (user.IsLocked && onBehalfOf is null) return Result<Order>.Fail("Dein Konto ist gesperrt.");
        var actor = onBehalfOf ?? user.Username;
        var origin = onBehalfOf is null ? "" : $" (eingetragen von {onBehalfOf} für {user.Username})";

        var ids = lines.Select(l => l.ArticleId).ToList();
        var articles = await db.Articles.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id);

        var now = DateTime.UtcNow;
        var order = new Order { UserId = user.Id, CreatedAt = now };
        var moves = new List<(Article Article, int Qty, OrderItem Item)>();

        foreach (var l in lines)
        {
            if (!articles.TryGetValue(l.ArticleId, out var a) || !a.IsActive)
                return Result<Order>.Fail("Ein Artikel in deinem Warenkorb ist nicht mehr verfügbar.");
            if (!_options.AllowNegativeStock && a.Stock < l.Quantity)
                return Result<Order>.Fail(a.Stock <= 0
                    ? $"„{a.Name}“ ist ausverkauft."
                    : $"Von „{a.Name}“ sind nur noch {a.Stock} verfügbar.");

            var item = new OrderItem
            {
                ArticleId = a.Id, ArticleName = a.Name, Quantity = l.Quantity,
                RegularPrice = a.Price, UnitPrice = a.CurrentPrice(now), UnitCost = a.PurchasePrice
            };
            order.Items.Add(item);
            moves.Add((a, l.Quantity, item));
        }

        order.Total = order.Items.Sum(i => i.LineTotal);
        order.DiscountTotal = order.Items.Sum(i => i.LineDiscount);

        // Limit für offene Zahlungen: neue Bestellung nur, wenn der offene Betrag danach im Limit bleibt
        if (onBehalfOf is null && user.CreditLimit is decimal limit)
        {
            var balance = await DebtService.BalanceAsync(db, user.Id);
            if (balance + order.Total > limit)
                return Result<Order>.Fail(
                    $"Dein Limit für offene Zahlungen von {limit:0.00} € ist erreicht (offen: {Math.Max(balance, 0):0.00} €). " +
                    "Bitte begleiche zuerst einen Teil deiner offenen Beträge.");
        }

        foreach (var (a, qty, item) in moves)
        {
            // Einkaufspreis aus den tatsächlich verbrauchten Chargen (älteste zuerst)
            item.UnitCost = await Batches.ConsumeAsync(db, a, qty);
            a.Stock -= qty;
            a.Version++;
        }
        db.Orders.Add(order);
        await db.SaveChangesAsync();   // hier greift die Konkurrenzprüfung über Article.Version

        foreach (var (a, qty, item) in moves)
        {
            db.StockMovements.Add(new StockMovement
            {
                ArticleId = a.Id, Type = MovementType.Verkauf, Quantity = -qty, StockAfter = a.Stock, UnitCost = item.UnitCost,
                Note = $"Bestellung #{order.Id}{origin}", Actor = actor, OrderId = order.Id
            });
            Audit.Add(db, actor, onBehalfOf is null ? "Bestellung" : "Entnahme eingetragen", a, qty, item.LineTotal,
                $"Bestellung #{order.Id}{origin}" + (item.LineDiscount > 0 ? $", Rabatt {item.LineDiscount:0.00}" : ""));
        }
        await db.SaveChangesAsync();
        await DebtService.AllocateAsync(db, user.Id);   // vorhandenes Guthaben wird direkt verrechnet
        await tx.CommitAsync();
        return Result<Order>.Success(order);
    }

    public async Task<Result> UpdateStatusAsync(int orderId, OrderStatus newStatus, string actor)
    {
        await using var db = _factory.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();

        var order = await db.Orders.Include(o => o.Items).Include(o => o.User)
            .FirstOrDefaultAsync(o => o.Id == orderId);
        if (order is null) return Result.Fail("Bestellung nicht gefunden.");
        if (!Transitions[order.Status].Contains(newStatus))
            return Result.Fail($"Der Status „{order.Status}“ kann nicht auf „{newStatus}“ geändert werden.");

        if (newStatus == OrderStatus.Storniert)
        {
            var ids = order.Items.Select(i => i.ArticleId).ToList();
            var articles = await db.Articles.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id);
            foreach (var item in order.Items)
            {
                if (!articles.TryGetValue(item.ArticleId, out var a)) continue;
                a.Stock += item.Quantity;
                a.Version++;
                // Zurückgenommene Ware wird wieder zur Charge mit dem damaligen Einkaufspreis und zuerst verkauft
                Batches.Add(db, a, item.Quantity, item.UnitCost, $"Storno Bestellung #{order.Id}", actor, order.CreatedAt);
                db.StockMovements.Add(new StockMovement
                {
                    ArticleId = a.Id, Type = MovementType.Stornierung, Quantity = item.Quantity,
                    StockAfter = a.Stock, Note = $"Storno Bestellung #{order.Id}", Actor = actor, OrderId = order.Id,
                    UnitCost = item.UnitCost
                });
                Audit.Add(db, actor, "Einbuchung", a, item.Quantity, null, $"Storno Bestellung #{order.Id}");
            }
        }

        Audit.Add(db, actor, "Statusänderung", amount: order.Total,
            details: $"Bestellung #{order.Id} von {order.User?.Username}: {order.Status} → {newStatus}");
        order.Status = newStatus;

        // Storno: bereits zugeordnete Zahlungen werden frei und auf andere offene Posten verteilt (sonst Guthaben)
        if (newStatus == OrderStatus.Storniert)
            db.PaymentAllocations.RemoveRange(db.PaymentAllocations.Where(a => a.OrderId == order.Id));

        try
        {
            await db.SaveChangesAsync();
            if (newStatus == OrderStatus.Storniert) await DebtService.AllocateAsync(db, order.UserId);
            await tx.CommitAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Fail("Der Bestand wurde gleichzeitig geändert. Bitte erneut versuchen.");
        }
        return Result.Success();
    }

    public async Task<List<Order>> GetOrdersAsync(int? userId = null, OrderStatus? status = null,
        DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.Orders.AsNoTracking().Include(o => o.Items).Include(o => o.User).AsQueryable();
        if (userId is not null) q = q.Where(o => o.UserId == userId);
        if (status is not null) q = q.Where(o => o.Status == status);
        if (fromUtc is not null) q = q.Where(o => o.CreatedAt >= fromUtc);
        if (toUtc is not null) q = q.Where(o => o.CreatedAt <= toUtc);
        return await q.OrderByDescending(o => o.CreatedAt).ToListAsync();
    }
}

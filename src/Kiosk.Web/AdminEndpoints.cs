using System.Globalization;
using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record AdminArticleRequest(string? Name, int CategoryId, decimal Price, int MinStock, int InitialStock, decimal? PurchasePrice,
    int? SupplierId);
public record FlagRequest(bool Value);
public record SaleRequest(decimal? SalePrice, bool Active, DateTime? Start, DateTime? End);
public record ActiveRequest(bool Active);
public record NameRequest(string? Name);
public record StockRequest(int ArticleId, MovementType Type, int Quantity, string? Note, decimal? UnitCost = null,
    int? Packs = null, int? PerPack = null, decimal? PackTotal = null, string? PackName = null);
public record BatchCostRequest(decimal UnitCost);
public record BatchDto(int Id, DateTime ReceivedAt, int Quantity, int Remaining, decimal? UnitCost, string? Note, string Actor);
public record CustomerRequest(string? Username, string? DisplayName);
public record LockRequest(bool Locked);
public record StatusRequest(OrderStatus Status);

public record AdminArticleDto(int Id, string Name, int CategoryId, string CategoryName, decimal Price, decimal? SalePrice,
    bool SaleActive, DateTime? SaleStart, DateTime? SaleEnd, bool OnSale, bool IsActive, int Stock, int MinStock, bool LowStock,
    decimal? PurchasePrice, int? SupplierId);
public record PurchasePriceDto(DateTime ValidFrom, decimal? Price, string Actor);
public record MovementDto(int Id, DateTime CreatedAt, int ArticleId, string ArticleName, string Type, int Quantity,
    int StockAfter, string? Note, string Actor, decimal? UnitCost = null);
public record CustomerDto(int Id, string Username, string DisplayName, bool IsLocked, bool MustChangePassword, DateTime CreatedAt,
    string Role, bool IsOwner, bool IsSupplier, bool HasPin = false);
public record NewCustomerDto(int Id, string Username, string Password);
public record PasswordDto(string Password);
public record AdminOrderItemDto(string Name, int Quantity, decimal UnitPrice, decimal RegularPrice, decimal LineTotal);
public record AdminOrderDto(int Id, DateTime CreatedAt, string Status, string Customer, string Username,
    decimal Total, decimal DiscountTotal, List<AdminOrderItemDto> Items, decimal Paid, int UserId);
public record AuditDto(int Id, DateTime Timestamp, string Actor, string Action, string? ArticleName,
    int? Quantity, decimal? Amount, string? Details);

/// <summary>Verwaltungs-API unter /api/admin, nur für Konten mit der Rolle Admin.</summary>
internal static class AdminEndpoints
{
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "admin";
    private static int ActorId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);

    // SQLite liefert Zeiten ohne Zeitzone; gespeichert wird UTC, also für den Browser so kennzeichnen.
    private static DateTime U(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? U(DateTime? d) => d is null ? null : U(d.Value);

    private static DateTime? ParseUtc(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static IResult Fail(string? message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(message ?? "Das hat leider nicht geklappt."), statusCode: status);

    private static AdminArticleDto ToDto(Article a, DateTime now) =>
        new(a.Id, a.Name, a.CategoryId, a.Category?.Name ?? "", a.Price, a.SalePrice, a.SaleActive,
            U(a.SaleStart), U(a.SaleEnd), a.IsOnSale(now), a.IsActive, a.Stock, a.MinStock, a.IsLowStock, a.PurchasePrice, a.SupplierId);

    private static AdminOrderDto ToDto(Order o, decimal paid) =>
        new(o.Id, U(o.CreatedAt), o.Status.ToString(), o.User?.DisplayName ?? "", o.User?.Username ?? "",
            o.Total, o.DiscountTotal,
            o.Items.Select(i => new AdminOrderItemDto(i.ArticleName, i.Quantity, i.UnitPrice, i.RegularPrice, i.LineTotal)).ToList(),
            paid, o.UserId);

    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/admin").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // ---------- Artikel, Kategorien, Angebote ----------
        g.MapGet("/articles", async (ArticleService svc) =>
        {
            var now = DateTime.UtcNow;
            return Results.Ok((await svc.ListAsync()).Select(a => ToDto(a, now)).ToList());
        });

        g.MapPost("/articles", async (AdminArticleRequest r, ArticleService svc, HttpContext ctx) =>
        {
            var res = await svc.CreateAsync(new ArticleInput(r.Name ?? "", r.CategoryId, r.Price, r.MinStock, r.InitialStock, r.PurchasePrice, r.SupplierId), Actor(ctx));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        });

        g.MapGet("/articles/{id:int}/purchase-history", async (int id, ArticleService svc) =>
            Results.Ok((await svc.GetPurchaseHistoryAsync(id)).Select(h => new PurchasePriceDto(U(h.ValidFrom), h.Price, h.Actor)).ToList()));

        g.MapPut("/articles/{id:int}", async (int id, AdminArticleRequest r, ArticleService svc, HttpContext ctx) =>
        {
            var res = await svc.UpdateAsync(id, new ArticleInput(r.Name ?? "", r.CategoryId, r.Price, r.MinStock, 0, r.PurchasePrice, r.SupplierId), Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        g.MapPost("/articles/{id:int}/sale", async (int id, SaleRequest r, ArticleService svc, HttpContext ctx) =>
        {
            var res = await svc.SetSaleAsync(id, r.SalePrice, r.Active, r.Start?.ToUniversalTime(), r.End?.ToUniversalTime(), Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        g.MapPost("/articles/{id:int}/active", async (int id, ActiveRequest r, ArticleService svc, HttpContext ctx) =>
        {
            var res = await svc.SetActiveAsync(id, r.Active, Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        g.MapPost("/categories", async (NameRequest r, ArticleService svc, HttpContext ctx) =>
        {
            var res = await svc.AddCategoryAsync(r.Name ?? "", Actor(ctx));
            return res.Ok ? Results.Ok(new CategoryDto(res.Value!.Id, res.Value.Name)) : Fail(res.Error);
        });

        // ---------- Lager ----------
        g.MapPost("/stock", async (StockRequest r, StockService svc, HttpContext ctx) =>
        {
            if (!Enum.IsDefined(r.Type)) return Fail("Unbekannte Buchungsart.");
            var qty = r.Quantity;
            var unit = r.UnitCost;
            string? batchNote = null;
            // Gebinde (Kasten, Packung): Gesamtpreis wird auf den Stückpreis umgerechnet
            if (r.Packs is not null)
            {
                if (r.Type != MovementType.Wareneingang) return Fail("Packungen können nur beim Wareneingang eingebucht werden.");
                var pack = StockService.FromPacks(r.Packs.Value, r.PerPack ?? 0, r.PackTotal ?? -1, r.PackName);
                if (!pack.Ok) return Fail(pack.Error);
                (qty, var packUnit, batchNote) = pack.Value;
                unit = packUnit;
            }
            if (r.Type != MovementType.Wareneingang && r.Type != MovementType.Inventurkorrektur) unit = null;
            var res = await svc.BookAsync(r.ArticleId, r.Type, qty, r.Note, Actor(ctx), unit, batchNote);
            return res.Ok ? Results.Ok(new { id = res.Value!.Id, stock = res.Value.Stock, quantity = qty, unitCost = unit })
                : Fail(res.Error);
        });

        g.MapPost("/batches/{id:int}/cost", async (int id, BatchCostRequest r, StockService svc, HttpContext ctx) =>
        {
            var res = await svc.CorrectBatchCostAsync(id, r.UnitCost, Actor(ctx));
            return res.Ok ? Results.Ok(new { unitCost = res.Value.Batch.UnitCost, alreadySold = res.Value.AlreadySold }) : Fail(res.Error);
        });

        g.MapGet("/articles/{id:int}/batches", async (int id, StockService svc, bool? all) =>
            Results.Ok((await svc.GetBatchesAsync(id, all == true)).Select(b =>
                new BatchDto(b.Id, U(b.ReceivedAt), b.Quantity, b.Remaining, b.UnitCost, b.Note, b.Actor)).ToList()));

        g.MapGet("/movements", async (StockService svc, int? articleId) =>
            Results.Ok((await svc.GetMovementsAsync(articleId)).Take(300).Select(m =>
                new MovementDto(m.Id, U(m.CreatedAt), m.ArticleId, m.Article?.Name ?? "", m.Type.ToString(),
                    m.Quantity, m.StockAfter, m.Note, m.Actor, m.UnitCost)).ToList()));

        // ---------- Kunden ----------
        // Alle Benutzerkonten mit Rollen (Inhaber, Admin, Lieferant, Kunde)
        g.MapGet("/customers", async (UserService svc) =>
            Results.Ok((await svc.ListAsync()).OrderByDescending(u => u.IsOwner).ThenBy(u => u.Role == UserRole.Admin ? 0 : 1)
                .ThenBy(u => u.Username).Select(u =>
                new CustomerDto(u.Id, u.Username, u.DisplayName, u.IsLocked, u.MustChangePassword, U(u.CreatedAt),
                    u.Role.ToString(), u.IsOwner, u.IsSupplier, u.PinHash != null)).ToList()));

        // Admin-Rechte: geben darf jeder Admin, entziehen nur der Inhaber
        g.MapPost("/customers/{id:int}/admin", async (int id, FlagRequest r, UserService svc, HttpContext ctx) =>
        {
            var res = await svc.SetAdminAsync(ActorId(ctx), id, r.Value);
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error, StatusCodes.Status403Forbidden);
        });

        g.MapPost("/customers/{id:int}/supplier", async (int id, FlagRequest r, UserService svc, HttpContext ctx) =>
        {
            var res = await svc.SetSupplierAsync(id, r.Value, Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        g.MapPost("/customers", async (CustomerRequest r, UserService svc, HttpContext ctx) =>
        {
            var res = await svc.CreateCustomerAsync(r.Username ?? "", r.DisplayName ?? "", Actor(ctx));
            return res.Ok
                ? Results.Ok(new NewCustomerDto(res.Value!.User.Id, res.Value.User.Username, res.Value.InitialPassword))
                : Fail(res.Error);
        });

        g.MapPost("/customers/{id:int}/lock", async (int id, LockRequest r, UserService svc, HttpContext ctx) =>
        {
            var allowed = await svc.CanManageAsync(ActorId(ctx), id);
            if (!allowed.Ok) return Fail(allowed.Error, StatusCodes.Status403Forbidden);
            if (id == ActorId(ctx) && r.Locked) return Fail("Du kannst dein eigenes Konto nicht sperren.");
            var res = await svc.SetLockedAsync(id, r.Locked, Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        g.MapPost("/customers/{id:int}/reset-password", async (int id, UserService svc, HttpContext ctx) =>
        {
            var allowed = await svc.CanManageAsync(ActorId(ctx), id);
            if (!allowed.Ok) return Fail(allowed.Error, StatusCodes.Status403Forbidden);
            var res = await svc.ResetPasswordAsync(id, Actor(ctx));
            return res.Ok ? Results.Ok(new PasswordDto(res.Value!)) : Fail(res.Error);
        });

        // ---------- Bestellungen ----------
        g.MapGet("/orders", async (OrderService svc, DebtService debts) =>
        {
            var list = (await svc.GetOrdersAsync()).Take(500).ToList();
            var paid = await debts.GetPaidByOrderAsync(list.Select(o => o.Id));
            return Results.Ok(list.Select(o => ToDto(o, paid.GetValueOrDefault(o.Id))).ToList());
        });

        g.MapPost("/orders/{id:int}/status", async (int id, StatusRequest r, OrderService svc, HttpContext ctx) =>
        {
            if (!Enum.IsDefined(r.Status)) return Fail("Unbekannter Status.");
            var res = await svc.UpdateStatusAsync(id, r.Status, Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        // ---------- Vorgangsprotokoll ----------
        g.MapGet("/audit", async (AuditService svc, string? search, string? from, string? to) =>
            Results.Ok((await svc.ListAsync(search, ParseUtc(from), ParseUtc(to))).Select(a =>
                new AuditDto(a.Id, U(a.Timestamp), a.Actor, a.Action, a.ArticleName, a.Quantity, a.Amount, a.Details)).ToList()));
    }
}

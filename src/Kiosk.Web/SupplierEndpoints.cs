using System.Security.Claims;
using Kiosk.Core.Models;
using Kiosk.Data.Services;

namespace Kiosk.Web;

public record SupplierRequestBody(SupplierRequestType Type, int? ArticleId, string? Name, int? CategoryId,
    decimal? SuggestedPrice, decimal? PurchasePrice, int? Quantity, string? Note);
public record ApproveBody(decimal? Price, decimal? PurchasePrice, int? CategoryId, int? MinStock, string? Note);
public record PaidBody(string? Note);

public record SupplierArticleDto(int Id, string Name, string Category, bool IsActive, int Stock, decimal Price,
    decimal CurrentPrice, decimal? PurchasePrice);
public record SupplierRequestDto(int Id, string Type, string Status, int SupplierId, string SupplierName, string SupplierUsername,
    int? ArticleId, string? ArticleName, int? CategoryId, decimal? SuggestedPrice, decimal? PurchasePrice, int? Quantity,
    string? Note, DateTime CreatedAt, DateTime? DecidedAt, string? DecidedBy, string? DecisionNote,
    decimal? CurrentPurchasePrice, decimal? CurrentPrice, int? CurrentStock);
public record SupplierPayableDto(int Id, int SupplierId, string SupplierName, int? RequestId, string Description, int Quantity,
    decimal UnitCost, decimal Amount, DateTime CreatedAt, bool IsPaid, DateTime? PaidAt, string? PaidBy, string? PaidNote);

/// <summary>
/// Lieferanten-Bereich (/api/supplier, nur Konten mit Lieferanten-Freischaltung, nur eigene Daten)
/// und Lieferanten-Verwaltung für Admins (/api/admin/suppliers).
/// </summary>
internal static class SupplierEndpoints
{
    private static int UserId(HttpContext ctx) => int.Parse(ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.NameIdentifier)!);
    private static string Actor(HttpContext ctx) => ApiEndpoints.ClaimValue(ctx.User, ClaimTypes.Name) ?? "admin";
    private static DateTime U(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? U(DateTime? d) => d is null ? null : U(d.Value);
    private static IResult Fail(string? message, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new ErrorResponse(message ?? "Das hat leider nicht geklappt."), statusCode: status);

    private static SupplierRequestDto ToDto(SupplierRequestView v) => new(v.Request.Id, v.Request.Type.ToString(),
        v.Request.Status.ToString(), v.Request.SupplierId, v.SupplierName, v.SupplierUsername, v.Request.ArticleId, v.ArticleName,
        v.Request.CategoryId, v.Request.SuggestedPrice, v.Request.PurchasePrice, v.Request.Quantity, v.Request.Note,
        U(v.Request.CreatedAt), U(v.Request.DecidedAt), v.Request.DecidedBy, v.Request.DecisionNote,
        v.CurrentPurchasePrice, v.CurrentPrice, v.CurrentStock);

    private static SupplierPayableDto ToDto(SupplierPayable p, string name) => new(p.Id, p.SupplierId, name, p.RequestId,
        p.Description, p.Quantity, p.UnitCost, p.Amount, U(p.CreatedAt), p.IsPaid, U(p.PaidAt), p.PaidBy, p.PaidNote);

    /// <summary>Prüft bei jedem Aufruf in der Datenbank, ob das Konto (noch) Lieferant ist.</summary>
    private static async Task<bool> IsSupplierAsync(UserService users, HttpContext ctx)
    {
        var u = await users.GetAsync(UserId(ctx));
        return u is { IsSupplier: true, IsLocked: false };
    }

    private static IResult NotSupplier() =>
        Results.Json(new ErrorResponse("Dieses Konto ist nicht als Lieferant freigeschaltet."), statusCode: StatusCodes.Status403Forbidden);

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/version", () => Results.Ok(new { version = VersionInfo.Current })).AllowAnonymous();

        // ---------- Lieferant: nur eigene Daten ----------
        var s = app.MapGroup("/api/supplier").RequireAuthorization();

        s.MapGet("/overview", async (SupplierService svc, UserService users, HttpContext ctx) =>
        {
            if (!await IsSupplierAsync(users, ctx)) return NotSupplier();
            var id = UserId(ctx);
            var now = DateTime.UtcNow;
            var articles = (await svc.GetOwnArticlesAsync(id)).Select(a => new SupplierArticleDto(a.Id, a.Name,
                a.Category?.Name ?? "", a.IsActive, a.Stock, a.Price, a.CurrentPrice(now), a.PurchasePrice)).ToList();
            var requests = (await svc.GetRequestsAsync(id)).Select(ToDto).ToList();
            var payables = (await svc.GetPayablesAsync(id)).Select(x => ToDto(x.Payable, x.SupplierName)).ToList();
            return Results.Ok(new
            {
                articles, requests, payables,
                openAmount = payables.Where(p => !p.IsPaid).Sum(p => p.Amount),
                paidAmount = payables.Where(p => p.IsPaid).Sum(p => p.Amount)
            });
        });

        s.MapPost("/requests", async (SupplierRequestBody b, SupplierService svc, UserService users, HttpContext ctx) =>
        {
            if (!await IsSupplierAsync(users, ctx)) return NotSupplier();
            var res = await svc.SubmitAsync(UserId(ctx), new SupplierRequestInput(b.Type, b.ArticleId, b.Name, b.CategoryId,
                b.SuggestedPrice, b.PurchasePrice, b.Quantity, b.Note));
            return res.Ok ? Results.Ok(new { id = res.Value!.Id }) : Fail(res.Error);
        });

        s.MapPost("/requests/{id:int}/withdraw", async (int id, SupplierService svc, UserService users, HttpContext ctx) =>
        {
            if (!await IsSupplierAsync(users, ctx)) return NotSupplier();
            var res = await svc.WithdrawAsync(UserId(ctx), id);
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        // ---------- Admin ----------
        var a = app.MapGroup("/api/admin/suppliers").RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        a.MapGet("", async (SupplierService svc) => Results.Ok(await svc.GetSuppliersAsync()));

        a.MapGet("/requests", async (SupplierService svc, bool? pending) =>
            Results.Ok((await svc.GetRequestsAsync(null, pending == true)).Select(ToDto).ToList()));

        a.MapGet("/pending-count", async (SupplierService svc) => Results.Ok(new { count = await svc.CountPendingAsync() }));

        a.MapPost("/requests/{id:int}/approve", async (int id, ApproveBody b, SupplierService svc, HttpContext ctx) =>
        {
            var res = await svc.ApproveAsync(id, new ApprovalInput(b.Price, b.PurchasePrice, b.CategoryId, b.MinStock, b.Note), Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        a.MapPost("/requests/{id:int}/reject", async (int id, ReasonRequest b, SupplierService svc, HttpContext ctx) =>
        {
            var res = await svc.RejectAsync(id, b.Reason, Actor(ctx));
            return res.Ok ? Results.Ok(new { id }) : Fail(res.Error);
        });

        a.MapGet("/payables", async (SupplierService svc) =>
            Results.Ok((await svc.GetPayablesAsync()).Select(x => ToDto(x.Payable, x.SupplierName)).ToList()));

        a.MapPost("/payables/{id:int}/paid", async (int id, PaidBody b, SupplierService svc, HttpContext ctx) =>
        {
            var res = await svc.MarkPaidAsync(id, null, b.Note, Actor(ctx));
            return res.Ok ? Results.Ok(new { amount = res.Value }) : Fail(res.Error);
        });

        a.MapPost("/{supplierId:int}/paid-all", async (int supplierId, PaidBody b, SupplierService svc, HttpContext ctx) =>
        {
            var res = await svc.MarkPaidAsync(null, supplierId, b.Note, Actor(ctx));
            return res.Ok ? Results.Ok(new { amount = res.Value }) : Fail(res.Error);
        });
    }
}

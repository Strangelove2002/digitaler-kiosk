using Kiosk.Core.Models;

namespace Kiosk.Data.Services;

/// <summary>
/// Schreibt einen Audit-Eintrag in denselben DbContext. Gespeichert wird zusammen mit der
/// eigentlichen Änderung, so entsteht nie eine Änderung ohne Protokoll (oder umgekehrt).
/// </summary>
public static class Audit
{
    public static void Add(KioskDbContext db, string actor, string action, Article? article = null,
        int? quantity = null, decimal? amount = null, string? details = null)
    {
        db.AuditLog.Add(new AuditEntry
        {
            Timestamp = DateTime.UtcNow,
            Actor = actor,
            Action = action,
            ArticleId = article?.Id == 0 ? null : article?.Id,
            ArticleName = article?.Name,
            Quantity = quantity,
            Amount = amount,
            Details = details
        });
    }
}

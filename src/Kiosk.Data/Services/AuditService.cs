using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

/// <summary>Lesender Zugriff auf das Vorgangsprotokoll (Schreiben passiert über <see cref="Audit"/>).</summary>
public class AuditService
{
    private readonly IDbContextFactory<KioskDbContext> _factory;
    public AuditService(IDbContextFactory<KioskDbContext> factory) => _factory = factory;

    /// <summary>Einzelnen Protokolleintrag schreiben (z. B. für Einstellungen außerhalb der Datenbank).</summary>
    public async Task WriteAsync(string actor, string action, string? details)
    {
        await using var db = _factory.CreateDbContext();
        Audit.Add(db, actor, action, null, details: details);
        await db.SaveChangesAsync();
    }

    public async Task<List<AuditEntry>> ListAsync(string? search = null, DateTime? fromUtc = null, DateTime? toUtc = null, int max = 500)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.AuditLog.AsNoTracking().AsQueryable();
        if (fromUtc is not null) q = q.Where(a => a.Timestamp >= fromUtc);
        if (toUtc is not null) q = q.Where(a => a.Timestamp <= toUtc);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(a => a.Actor.Contains(s) || a.Action.Contains(s)
                             || (a.ArticleName != null && a.ArticleName.Contains(s))
                             || (a.Details != null && a.Details.Contains(s)));
        }
        return await q.OrderByDescending(a => a.Timestamp).ThenByDescending(a => a.Id).Take(max).ToListAsync();
    }
}

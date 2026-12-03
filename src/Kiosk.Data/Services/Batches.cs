using Kiosk.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

/// <summary>
/// Chargen-Verwaltung (FIFO). Jede Einbuchung legt eine Charge mit eigenem Einkaufspreis an;
/// jeder Abgang verbraucht die ältesten Chargen zuerst. So zählt für den Gewinn immer der
/// Einkaufspreis der Ware, die tatsächlich verkauft wurde.
/// </summary>
public static class Batches
{
    /// <summary>Neue Charge (wird mit dem nächsten SaveChanges gespeichert).</summary>
    public static StockBatch Add(KioskDbContext db, Article a, int quantity, decimal? unitCost, string? note, string actor,
        DateTime? receivedAt = null)
    {
        var b = new StockBatch
        {
            ArticleId = a.Id, Quantity = quantity, Remaining = quantity,
            UnitCost = unitCost is null ? null : Math.Round(unitCost.Value, 2),
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 200)],
            Actor = actor, ReceivedAt = receivedAt ?? DateTime.UtcNow
        };
        db.StockBatches.Add(b);
        return b;
    }

    /// <summary>
    /// Verbraucht <paramref name="quantity"/> Stück nach FIFO und liefert den durchschnittlichen Einkaufspreis
    /// je Stück (auf Cent gerundet). Chargen ohne Preis und fehlende Menge (negativer Bestand) werden mit dem
    /// hinterlegten Einkaufspreis des Artikels bewertet; ist gar kein Preis bekannt, kommt null zurück.
    /// </summary>
    public static async Task<decimal?> ConsumeAsync(KioskDbContext db, Article a, int quantity)
    {
        if (quantity <= 0) return a.PurchasePrice;
        var open = await db.StockBatches.Where(b => b.ArticleId == a.Id && b.Remaining > 0)
            .OrderBy(b => b.ReceivedAt).ThenBy(b => b.Id).ToListAsync();
        // Bereits im selben Vorgang geänderte (noch nicht gespeicherte) Chargen berücksichtigen
        open = open.Where(b => b.Remaining > 0).ToList();

        decimal total = 0;
        int known = 0, left = quantity;
        foreach (var b in open)
        {
            if (left == 0) break;
            var take = Math.Min(left, b.Remaining);
            b.Remaining -= take;
            left -= take;
            var cost = b.UnitCost ?? a.PurchasePrice;
            if (cost is not null) { total += cost.Value * take; known += take; }
        }
        if (left > 0 && a.PurchasePrice is not null) { total += a.PurchasePrice.Value * left; known += left; }
        if (known == 0) return null;
        // Unbekannte Teilmengen werden mit dem Durchschnitt der bekannten bewertet
        return Math.Round(total / known, 2, MidpointRounding.AwayFromZero);
    }
}

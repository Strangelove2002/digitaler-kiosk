namespace Kiosk.Core.Models;

public class User
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Customer;
    public bool IsLocked { get; set; }
    public bool MustChangePassword { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    /// <summary>Zufälliger Dateiname des Profilbilds im Datenverzeichnis (nie öffentlich ausgeliefert).</summary>
    public string? AvatarFile { get; set; }
    /// <summary>Optionales Schuldenlimit. Ist es erreicht, sind keine neuen Bestellungen möglich.</summary>
    public decimal? CreditLimit { get; set; }
    /// <summary>Inhaber: höchste Rechte, kann nicht gesperrt oder herabgestuft werden; nur er entzieht Admin-Rechte.</summary>
    public bool IsOwner { get; set; }
    /// <summary>Lieferant: darf Artikel, Preise und Lieferungen melden (wirksam nach Genehmigung). Zusätzlich normal einkaufen.</summary>
    public bool IsSupplier { get; set; }
    /// <summary>Geburtstag (nur Tag und Monat), freiwillig – wird dann am Tag im Kiosk angezeigt.</summary>
    public int? BirthMonth { get; set; }
    public int? BirthDay { get; set; }
    /// <summary>Freiwillig: Abzeichen und Lieblingsprodukt auf dem Profil für andere sichtbar.</summary>
    public bool PublicProfile { get; set; }
    public int? FavoriteArticleId { get; set; }
    /// <summary>PIN für den Kiosk-Tablet-Modus (gehasht). Null = am Tablet nicht verfügbar.</summary>
    public string? PinHash { get; set; }
    public int PinFailures { get; set; }
    public DateTime? PinLockedUntil { get; set; }
    public List<Order> Orders { get; set; } = new();
}

/// <summary>Meldung eines Lieferanten: neuer Artikel, neuer Einkaufspreis oder Lieferung. Wirkt erst nach Genehmigung.</summary>
public class SupplierRequest
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public SupplierRequestType Type { get; set; }
    public SupplierRequestStatus Status { get; set; } = SupplierRequestStatus.Pending;
    public int? ArticleId { get; set; }
    public string? Name { get; set; }                  // neuer Artikel
    public int? CategoryId { get; set; }               // neuer Artikel
    public decimal? SuggestedPrice { get; set; }       // Wunsch-Verkaufspreis (neuer Artikel)
    public decimal? PurchasePrice { get; set; }        // Preis, den der Lieferant bekommt
    public int? Quantity { get; set; }                 // gelieferte Menge
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public string? DecisionNote { get; set; }
}

/// <summary>Betrag, den der Kiosk einem Lieferanten schuldet (aus einer genehmigten Lieferung).</summary>
public class SupplierPayable
{
    public int Id { get; set; }
    public int SupplierId { get; set; }
    public int? RequestId { get; set; }
    public int? ArticleId { get; set; }
    public string Description { get; set; } = "";
    public int Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsPaid { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? PaidBy { get; set; }
    public string? PaidNote { get; set; }
}

/// <summary>Zahlung oder Gutschrift eines Nutzers. Wird nie gelöscht, nur storniert (mit Begründung).</summary>
public class Payment
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public PaymentMethod Method { get; set; }
    public string? Note { get; set; }
    public string RecordedBy { get; set; } = "";
    public bool IsReversed { get; set; }
    public DateTime? ReversedAt { get; set; }
    public string? ReversedBy { get; set; }
    public string? ReversalReason { get; set; }
}

/// <summary>Welcher Teil einer Zahlung welchen offenen Posten (Bestellung oder Nachbelastung) begleicht.</summary>
public class PaymentAllocation
{
    public int Id { get; set; }
    public int PaymentId { get; set; }
    public int? OrderId { get; set; }
    public int? AdjustmentId { get; set; }
    public decimal Amount { get; set; }
}

/// <summary>Nachbelastung (erhöht die Schulden) mit Pflicht-Begründung.</summary>
public class DebtAdjustment
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";
}

public class Category
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public List<Article> Articles { get; set; } = new();
}

public class Article
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int CategoryId { get; set; }
    public Category? Category { get; set; }

    public decimal Price { get; set; }            // regulärer Preis
    public decimal? SalePrice { get; set; }       // Angebotspreis
    public bool SaleActive { get; set; }          // Aktiv-Schalter
    public DateTime? SaleStart { get; set; }      // optionaler Zeitraum (UTC)
    public DateTime? SaleEnd { get; set; }

    public bool IsActive { get; set; } = true;
    public int Stock { get; set; }
    public int MinStock { get; set; }

    /// <summary>Aktueller Einkaufspreis je Stück (optional). Änderungen stehen in der Einkaufspreis-Historie.</summary>
    public decimal? PurchasePrice { get; set; }

    /// <summary>Lieferant dieses Artikels (optional).</summary>
    public int? SupplierId { get; set; }

    /// <summary>Optimistic Concurrency, verhindert gleichzeitiges Überschreiben.</summary>
    public int Version { get; set; }

    /// <summary>Gilt das Angebot zum Zeitpunkt <paramref name="utcNow"/>?</summary>
    public bool IsOnSale(DateTime utcNow) =>
        SaleActive && SalePrice is > 0 && SalePrice < Price
        && (SaleStart is null || SaleStart <= utcNow)
        && (SaleEnd is null || SaleEnd >= utcNow);

    public decimal CurrentPrice(DateTime utcNow) => IsOnSale(utcNow) ? SalePrice!.Value : Price;

    public bool IsLowStock => Stock <= MinStock;
}

public class StockMovement
{
    public int Id { get; set; }
    public int ArticleId { get; set; }
    public Article? Article { get; set; }
    public MovementType Type { get; set; }
    /// <summary>Vorzeichenbehaftete Änderung: +5 = Zugang, -2 = Abgang.</summary>
    public int Quantity { get; set; }
    public int StockAfter { get; set; }
    public string? Note { get; set; }
    public string Actor { get; set; } = "";
    public int? OrderId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Einkaufspreis je Stück zum Buchungszeitpunkt (für Abschreibungen bei Schwund/Inventur).</summary>
    /// <summary>Nur manuelle Verkäufe (ohne Bestellung): Verkaufspreis je Stück zum Buchungszeitpunkt.</summary>
    public decimal? UnitPrice { get; set; }
    public decimal? UnitCost { get; set; }
}

/// <summary>Ein Eintrag der Einkaufspreis-Historie: ab wann welcher Einkaufspreis galt.</summary>
public class PurchasePriceChange
{
    public int Id { get; set; }
    public int ArticleId { get; set; }
    /// <summary>null = Einkaufspreis wurde entfernt.</summary>
    public decimal? Price { get; set; }
    public DateTime ValidFrom { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";
}

/// <summary>Favorit eines Nutzers.</summary>
public class Favorite
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public int ArticleId { get; set; }
}

public class Order
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Neu;
    public decimal Total { get; set; }
    public decimal DiscountTotal { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>„Einen ausgeben“: Bestellung zahlt der Besteller, die Ware ist für diese Person.</summary>
    public int? GiftToUserId { get; set; }
    public string? GiftMessage { get; set; }
    public List<OrderItem> Items { get; set; } = new();
}

public class OrderItem
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int ArticleId { get; set; }
    public string ArticleName { get; set; } = "";   // Snapshot
    public int Quantity { get; set; }
    public decimal RegularPrice { get; set; }       // Snapshot
    public decimal UnitPrice { get; set; }          // tatsächlich berechnet
    public decimal? UnitCost { get; set; }          // Einkaufspreis zum Verkaufszeitpunkt (Snapshot)
    public decimal LineTotal => UnitPrice * Quantity;
    public decimal LineDiscount => (RegularPrice - UnitPrice) * Quantity;
}

/// <summary>Lückenloses Vorgangsprotokoll. Wird nur angefügt, nie geändert oder gelöscht.</summary>
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";       // z. B. "Bestellung", "Einbuchung", "Preisänderung"
    public int? ArticleId { get; set; }
    public string? ArticleName { get; set; }
    public int? Quantity { get; set; }
    public decimal? Amount { get; set; }
    public string? Details { get; set; }
}

/// <summary>
/// Charge: eine Einbuchung mit eigenem Einkaufspreis. Verkäufe und Ausbuchungen verbrauchen die
/// Chargen nach dem FIFO-Prinzip (älteste zuerst). Summe Remaining = Artikelbestand (sofern nicht negativ).
/// </summary>
public class StockBatch
{
    public int Id { get; set; }
    public int ArticleId { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    public int Quantity { get; set; }
    public int Remaining { get; set; }
    /// <summary>Einkaufspreis je Stück; null = unbekannt (dann gilt der hinterlegte Einkaufspreis des Artikels).</summary>
    public decimal? UnitCost { get; set; }
    /// <summary>z. B. „2 × Kasten à 20 Stück für 31,98 €“.</summary>
    public string? Note { get; set; }
    public string Actor { get; set; } = "";
}

/// <summary>Bewertung eines Artikels durch einen Käufer (eine je Nutzer und Artikel, änderbar).</summary>
public class Rating
{
    public int Id { get; set; }
    public int ArticleId { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public int Stars { get; set; }
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Produktwunsch eines Kunden; andere können ihn liken.</summary>
public class Wish
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public string Name { get; set; } = "";
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Vom Admin als umgesetzt markiert (Artikel ist im Sortiment).</summary>
    public bool IsDone { get; set; }
    public DateTime? DoneAt { get; set; }
    public string? DoneBy { get; set; }
    public List<WishLike> Likes { get; set; } = new();
}

public class WishLike
{
    public int WishId { get; set; }
    public int UserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

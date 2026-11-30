namespace Kiosk.Core.Models;

public enum UserRole { Customer = 0, Admin = 1 }

/// <summary>Darstellung der Oberfläche. System = folgt der Einstellung des Geräts.</summary>
public enum ThemePreference { System = 0, Light = 1, Dark = 2 }

/// <summary>Zahlungsart. Gutschrift = Korrektur zugunsten des Nutzers (Begründung Pflicht).</summary>
/// <summary>Art einer Lieferanten-Anfrage. Wirksam erst nach Genehmigung durch einen Admin.</summary>
public enum SupplierRequestType { NewArticle = 0, PriceChange = 1, Delivery = 2 }

public enum SupplierRequestStatus { Pending = 0, Approved = 1, Rejected = 2, Withdrawn = 3 }

public enum PaymentMethod { Bar = 0, Ueberweisung = 1, PayPal = 2, Karte = 3, Sonstiges = 4, Gutschrift = 5 }

public enum OrderStatus { Neu = 0, InBearbeitung = 1, Erledigt = 2, Storniert = 3 }

/// <summary>Art einer Lagerbewegung. Positive Typen erhöhen, negative senken den Bestand.</summary>
public enum MovementType
{
    Wareneingang = 0,       // +
    Inventurkorrektur = 1,  // +/- (Vorzeichen in Quantity)
    Verkauf = 2,            // -
    Schwund = 3,            // -
    Eigenverbrauch = 4,     // -
    Stornierung = 5         // + (Rückbuchung einer stornierten Bestellung)
}

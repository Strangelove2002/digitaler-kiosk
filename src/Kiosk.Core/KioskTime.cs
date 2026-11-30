namespace Kiosk.Core;

/// <summary>
/// Ortszeit für Auswertungen und Exporte. Der Server kann in UTC laufen (z. B. Linux-Container),
/// Tages- und Monatsgrenzen sollen aber der deutschen Zeit folgen.
/// Überschreibbar mit der Umgebungsvariablen KIOSK_TIMEZONE (IANA-Name, z. B. Europe/Vienna).
/// </summary>
public static class KioskTime
{
    public static TimeZoneInfo Zone { get; } = Resolve();

    private static TimeZoneInfo Resolve()
    {
        var id = Environment.GetEnvironmentVariable("KIOSK_TIMEZONE");
        foreach (var candidate in new[] { id, "Europe/Berlin", "W. Europe Standard Time" })
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            try { return TimeZoneInfo.FindSystemTimeZoneById(candidate); }
            catch (Exception) { /* nächsten Kandidaten versuchen */ }
        }
        return TimeZoneInfo.Local;
    }

    /// <summary>Wandelt einen als UTC gespeicherten Zeitpunkt in Ortszeit um.</summary>
    public static DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    /// <summary>Wandelt eine Ortszeit in UTC um.</summary>
    public static DateTime ToUtc(DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zone);
}

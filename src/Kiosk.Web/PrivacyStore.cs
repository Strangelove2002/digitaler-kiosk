namespace Kiosk.Web;

/// <summary>
/// Datenschutzerklärung als einfache Textdatei (datenschutz.md) im Datenordner.
/// Solange keine eigene Fassung gespeichert ist, wird die Vorlage angezeigt.
/// Formatierung: „# “ / „## “ = Überschrift, „- “ = Aufzählung, Leerzeile = neuer Absatz.
/// </summary>
public sealed class PrivacyStore
{
    public const int MaxLength = 40_000;
    private readonly string _file;
    private readonly object _lock = new();

    public PrivacyStore(string dataFolder) => _file = Path.Combine(dataFolder, "datenschutz.md");

    public (string Text, bool IsTemplate, DateTime? UpdatedAt) Get()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_file))
                    return (File.ReadAllText(_file), false, File.GetLastWriteTimeUtc(_file));
            }
            catch { /* unlesbar: Vorlage zeigen */ }
            return (Template, true, null);
        }
    }

    public void Save(string text)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, text.Replace("\r\n", "\n"));
            File.Move(tmp, _file, overwrite: true);
        }
    }

    public void Reset()
    {
        lock (_lock) { if (File.Exists(_file)) File.Delete(_file); }
    }

    /// <summary>Vorlage – bitte die Angaben in [eckigen Klammern] ersetzen. Keine Rechtsberatung.</summary>
    public const string Template = """
# Datenschutzerklärung

Stand: [Datum]

## 1. Verantwortlich

[Vor- und Nachname]
[Straße und Hausnummer]
[PLZ Ort]
E-Mail: [E-Mail-Adresse]

Der Digitale Kiosk ist ein privates, nicht gewerbliches Angebot für Kolleginnen und Kollegen am Arbeitsplatz.

## 2. Welche Daten wir verarbeiten

- Konto: Benutzername, Anzeigename, Rolle (Kunde, Lieferant, Admin) und dein Passwort – das Passwort nur als sicherer Hash, niemals im Klartext.
- Profilbild, falls du eines hochlädst.
- Bestellungen: gekaufte Artikel, Mengen, Preise und Zeitpunkte.
- Offene Zahlungen: offene Beträge, Zahlungen, Gutschriften und Korrekturen.
- Bewertungen: Sterne, Kommentar und Zeitpunkt.
- Wünsche: gewünschte Produkte, Notiz, Zeitpunkt und wer welchen Wunsch geliked hat.
- Social Hub: Pinnwand-Beiträge und Reaktionen, Stimmen bei Umfragen, eingetragene Pong-Ergebnisse, „Einen ausgeben“ (wer wem was ausgibt, Nachricht), freiwillig angegebener Geburtstag (Tag und Monat), Lieblingsprodukt und persönliche Nachrichten.
- Lieferanten: gemeldete Artikel, Lieferungen, Preise und Abrechnungen.
- Einstellungen wie die gewählte Darstellung (hell/dunkel).
- Ein Protokoll wichtiger Vorgänge (z. B. Buchungen, Preisänderungen), damit Bestand und Kasse nachvollziehbar bleiben.
- Technische Daten beim Aufruf, insbesondere deine IP-Adresse (siehe Punkt 5).

## 3. Zwecke und Rechtsgrundlagen

- Betrieb des Kiosks, Abwicklung deiner Bestellungen und offenen Zahlungen sowie Abrechnung mit Lieferanten: Art. 6 Abs. 1 lit. b DSGVO (Nutzungsverhältnis).
- Protokoll, Sicherungskopien und Schutz vor Missbrauch: Art. 6 Abs. 1 lit. f DSGVO (berechtigtes Interesse an einem sicheren, nachvollziehbaren Betrieb).
- Profilbild, Bewertungen, Wünsche und alles im Social Hub (Beiträge, Geburtstag, öffentliches Profil, Pong-Ergebnisse) sind freiwillig: Art. 6 Abs. 1 lit. a DSGVO (Einwilligung). Du kannst sie jederzeit selbst ändern oder löschen.

## 4. Wer deine Daten sieht

- Admins des Kiosks sehen Konten, Bestellungen und offene Zahlungen, soweit das für den Betrieb nötig ist.
- Bewertungen und Wünsche sind für alle angemeldeten Nutzer sichtbar – zusammen mit deinem Anzeigenamen und, falls vorhanden, deinem Profilbild. Wie viele Likes ein Wunsch hat, sehen alle; wer geliked hat, wird nicht angezeigt.
- Im Social Hub sehen alle angemeldeten Nutzer Pinnwand-Beiträge, eingetragene Pong-Ergebnisse und – falls angegeben – deinen Geburtstag (ohne Jahr). Abzeichen und Lieblingsprodukt nur, wenn du dein Profil öffentlich machst. Bei Umfragen werden nur Summen gezeigt, nie wer wie abgestimmt hat.
- Was du kaufst, ist nie öffentlich. Ausnahme: Wenn du jemandem etwas ausgibst und das ausdrücklich in den Neuigkeiten zeigen lässt.
- Eine Weitergabe zu Werbezwecken findet nicht statt. Es gibt kein Tracking und keine Analyse-Werkzeuge.

## 5. Hosting und Cloudflare

Der Kiosk läuft auf einem eigenen Server des Verantwortlichen. Für den Zugriff über das Internet wird Cloudflare (Cloudflare, Inc., USA, bzw. Cloudflare Germany GmbH) als Vermittler (Tunnel und Zwischenspeicher) eingesetzt. Dabei verarbeitet Cloudflare technische Verbindungsdaten wie deine IP-Adresse. Cloudflare ist unter dem EU-US Data Privacy Framework zertifiziert. Rechtsgrundlage ist Art. 6 Abs. 1 lit. f DSGVO (sicherer und erreichbarer Betrieb). Mehr: https://www.cloudflare.com/de-de/privacypolicy/

## 6. Cookies

Es wird nur ein technisch notwendiges Anmelde-Cookie gesetzt, damit du angemeldet bleibst. Es enthält keine Werbe- oder Tracking-Informationen und wird beim Abmelden gelöscht.

## 7. Speicherdauer

- Kontodaten speichern wir, solange dein Konto besteht.
- Bestellungen, Zahlungen und das Protokoll bewahren wir auf, solange sie für die Abrechnung nachvollziehbar sein müssen, längstens [Zeitraum, z. B. 3 Jahre].
- Profilbild, Bewertungen und Wünsche löschst du jederzeit selbst; mit deinem Konto werden sie ebenfalls gelöscht.
- Automatische Sicherungskopien werden nach [Zeitraum] überschrieben.

## 8. Deine Rechte

Du hast das Recht auf Auskunft (Art. 15 DSGVO), Berichtigung (Art. 16), Löschung (Art. 17), Einschränkung der Verarbeitung (Art. 18), Datenübertragbarkeit (Art. 20) und Widerspruch (Art. 21). Eine Einwilligung kannst du jederzeit für die Zukunft widerrufen. Melde dich dafür einfach unter der oben genannten E-Mail-Adresse.

Außerdem kannst du dich bei einer Datenschutz-Aufsichtsbehörde beschweren, zum Beispiel bei der Landesbeauftragten für den Datenschutz Niedersachsen (https://www.lfd.niedersachsen.de).
""";
}

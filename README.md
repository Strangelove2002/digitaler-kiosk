# Digitaler Kiosk

## Stand
- Schritt 1: Datenmodell, SQLite, Erst-Setup, Backup (`Kiosk.Core`, `Kiosk.Data`)
- Schritt 2: Geschäftslogik (`Kiosk.Data/Services`) und Selbsttest (`Kiosk.Smoke`)
- Schritt 3: Webserver und Kunden-Web-App (`Kiosk.Web`), startbar über `Kiosk.Host`
- Admin-Bereich im Browser: Artikel, Angebote, Kategorien, Lager, Kunden, Bestellungen, Protokoll
- Erweiterung Paket 1: Datenbank-Migrationen, Seitenleiste, Darkmode pro Nutzer, Profilbild, Einstellungsseite
- Erweiterung Paket 2: Offene Zahlungen, Teilzahlungen, Korrekturen, Limit, Kassenbuch, CSV-Export

## Einrichten (PowerShell im Ordner mit dieser README)

Die Projektmappe `DigitalerKiosk.sln` ist enthalten, es muss nichts mehr eingetragen werden.

    dotnet build
    dotnet run --project src\Kiosk.Smoke

Der Selbsttest nutzt eine temporäre Datenbank und meldet jede Prüfung mit OK oder FEHLER.

## Services (Schritt 2)
| Service | Aufgaben |
|---|---|
| `ArticleService` | Artikel und Kategorien, Preisänderung, Angebote (Aktiv-Schalter und Zeitraum), Aktivieren/Deaktivieren, Liste mit Suche/Filter, niedriger Bestand |
| `StockService` | Ein-/Ausbuchen (Wareneingang, Schwund, Eigenverbrauch, Verkauf, Inventurkorrektur) mit Notiz, Schutz vor negativem Bestand, Bewegungsliste |
| `OrderService` | Bestellung mit serverseitiger Preis- und Bestandsprüfung in einer Transaktion, Statusfluss, Storno mit Rückbuchung |
| `UserService` | Kunden anlegen, sperren/freigeben, Passwort-Reset, Login mit Fehlversuch-Sperre, Passwort ändern |

Jede Änderung schreibt im selben Speichervorgang einen Eintrag ins Audit-Log.

## Schritt 3: Anwendung starten

    dotnet sln add src\Kiosk.Web src\Kiosk.Host
    dotnet build
    dotnet run --project src\Kiosk.Host -- --demo --lan

- `--demo` legt Beispielartikel und den Kunden `kunde` an (Passwort wird angezeigt). Nur beim ersten Mal nötig.
- `--lan` erlaubt den Zugriff von anderen Geräten im Netzwerk (wird gespeichert). `--local` schaltet das wieder ab.
- `--port 5081` ändert den Port (wird gespeichert). Standard: 5080.
- `--add-customer anna` legt einen weiteren Kunden an.
- `--reset-admin` setzt das Admin-Passwort neu (falls das Einmal-Passwort verloren ging).
- Beim ersten Start wird das Admin-Passwort einmalig angezeigt.

Öffnen: `http://localhost:5080` auf diesem PC, andere Geräte nutzen die angezeigte `http://<IP>:5080`-Adresse.
Beim ersten Start mit `--lan` fragt die Windows-Firewall: Zugriff für **private Netzwerke** erlauben.
Beenden mit Strg+C. Einstellungen: `%LOCALAPPDATA%\DigitalerKiosk\settings.json`.

## Admin-Bereich

Im Browser als `admin` anmelden (gleiche Adresse wie der Shop). Oben erscheinen dann:
**Artikel** (anlegen, bearbeiten, Angebot, aktivieren/deaktivieren, Kategorien), **Lager** (ein-/ausbuchen, Bewegungen),
**Kunden** (anlegen, sperren, Passwort zurücksetzen), **Bestellungen** (Status ändern, stornieren),
**Protokoll** (alle Vorgänge mit Suche und Zeitraum) und **Shop** (Kundensicht).

## Erweiterung Paket 1: Migrationen, Seitenleiste, Darkmode, Profilbild

**Neu:**
- Seitenleiste links mit Profil, Navigation, Warenkorb und Darstellungs-Umschalter (☀️ Hell / 🌙 Dunkel / 🖥️ System).
  Auf dem Handy klappt sie über ☰ auf.
- Die Darstellung wird **pro Nutzer in der Datenbank** gespeichert und beim Login automatisch angewendet.
- **Einstellungen:** Profilbild hochladen, ersetzen, entfernen; Darstellung; Passwort ändern.
- Profilbild: nur JPG/PNG/WebP, max. 2 MB. Der Server prüft die Datei am Inhalt (nicht am Namen), schneidet
  quadratisch zu, verkleinert auf 256×256 und speichert sie neu als PNG unter einem zufälligen Namen im
  Datenverzeichnis. Abrufbar nur angemeldet und nur das eigene Bild. Ohne Bild erscheinen die Initialen.

**Datenbank-Migrationen:** Beim Start prüft das Programm die Schema-Version (`PRAGMA user_version`) und ergänzt
fehlende Spalten. Vorher legt es automatisch eine Sicherung an. Bestehende Daten bleiben erhalten.

**Datenverzeichnis** `%LOCALAPPDATA%\DigitalerKiosk\`:

| Eintrag | Inhalt |
|---|---|
| `kiosk.db` | Datenbank |
| `settings.json` | Port und Netzwerkzugriff |
| `avatars\` | Profilbilder (nicht über das Web erreichbar) |
| `backups\` | automatische Sicherungen vor Updates |

**Neue Abhängigkeit:** SkiaSharp 2.88.8 (MIT-Lizenz). `dotnet build` lädt das Paket beim ersten Mal von nuget.org.

**Selbsttest:** `dotnet run --project src\Kiosk.Smoke` prüft jetzt zusätzlich die Migration einer alten Datenbank,
die Bildprüfung und die Rechtetrennung über echte HTTP-Aufrufe (Testserver auf Port 5199, nur localhost).

## Erweiterung Paket 2: Offene Zahlungen

**Prinzip:** Jede Bestellung ist zunächst offen (angeschrieben). Zahlungen werden automatisch mit den ältesten
offenen Posten verrechnet; so entstehen Teilzahlungen pro Posten („bezahlt“ / „Rest“). Eine Überzahlung wird
Guthaben und mit der nächsten Bestellung verrechnet. Stornierte Bestellungen erzeugen keinen offenen Betrag; bereits
zugeordnetes Geld wird automatisch umverteilt.

**Für Nutzer:** „Offene Zahlungen“ mit offenem Betrag, offenen Posten, Zahlungsverlauf, Erinnerung bei Posten älter als
30 Tage oder hohem Betrag. Badge „Offen: …“ in der Seitenleiste. Bei Bestellungen steht „offen / teilweise / bezahlt“.
Der Server liefert immer nur das eigene Konto (Nutzer-ID aus der Anmeldung, nie aus der Anfrage).

**Für Admins:**
- **Offene Zahlungen:** Übersicht aller Nutzer (sortierbar, Filter „nur mit offenen Zahlungen“, Mindestbetrag, Suche), Detailansicht mit
  Zahlung erfassen (voll/teilweise), „Als bezahlt markieren“ je Posten, Korrekturen (Gutschrift oder Nachbelastung,
  Begründung Pflicht), Zahlung stornieren (Begründung Pflicht), Limit für offene Zahlungen je Nutzer.
- **Limit:** Würde eine Bestellung das Limit überschreiten, wird sie abgelehnt.
- **Kassenbuch:** Zahlungseingänge je Tag, Woche, Monat oder Zeitraum, Summen je Zahlungsart, Drucken als Tagesabschluss.
- **Export:** CSV für Excel (Semikolon, deutsches Zahlenformat) für Übersicht, Einzelkonto und Kassenbuch.
- **Offenen Betrag eintragen** (Offene Zahlungen → „+ Offenen Betrag eintragen“, im Detail oder unter Kunden → „Offene Zahlungen“):
  Artikel auf einen Nutzer buchen (Bestand wird abgebucht, Limit gilt nicht) oder freien Betrag mit Begründung
  eintragen, z. B. beim einmaligen Übertragen einer alten Strichliste.
- **Bezahlt setzen:** „Alles als bezahlt markieren“ im Konto, „Als bezahlt markieren“ je Posten und direkt an jeder Bestellung.
- Alle Vorgänge stehen im Protokoll. Zahlungen werden nie gelöscht, nur storniert.

**Migration:** Version 2 legt die Tabellen `Payments`, `PaymentAllocations`, `DebtAdjustments` und die Spalte
`Users.CreditLimit` an. Vorher wird automatisch gesichert. Bestehende Bestellungen gelten danach als offen.

**Wortwahl:** In der Oberfläche heißt es bewusst „Offene Zahlungen“ statt „Schulden“. Intern (Code, API unter
`/api/debts`, Tabellennamen) bleiben die englischen Namen unverändert.

## Betrieb auf einem anderen PC (z. B. zu Hause)

### 1. Programm erzeugen (auf einem PC mit .NET 8 SDK)
Doppelklick auf `veroeffentlichen.cmd`. Ergebnis ist der Ordner `publish` mit `Kiosk.Host.exe`, `wwwroot` und
`kiosk-starten.cmd`. Diese Version enthält .NET selbst; auf dem Ziel-PC muss nichts installiert werden.

### 2. Auf den Ziel-PC kopieren
Ordner `publish` z. B. nach `C:\Kiosk` kopieren und `kiosk-starten.cmd` starten.

### 3. Vorhandene Daten mitnehmen (optional)
1. Kiosk auf dem alten PC beenden (Strg+C).
2. Den kompletten Ordner `%LOCALAPPDATA%\DigitalerKiosk` (Datenbank, Profilbilder, Einstellungen, Sicherungen)
   auf den neuen PC an dieselbe Stelle kopieren, unter dem Windows-Konto, das den Kiosk startet.
3. Kiosk auf dem neuen PC starten. Ohne Kopie startet er leer und zeigt ein neues Admin-Passwort.

### 4. Dauerbetrieb
- Energieoptionen: Ruhezustand/Energiesparen für den Kiosk-PC ausschalten.
- Autostart bei der Anmeldung (PowerShell, Pfad anpassen):

      schtasks /Create /TN "Digitaler Kiosk" /TR "C:\Kiosk\Kiosk.Host.exe" /SC ONLOGON /RL LIMITED

### 5. Zugriff von außerhalb (Internet)
Der Kiosk spricht nur HTTP, also unverschlüsselt. **Nicht** per Portfreigabe im Router direkt ins Internet stellen:
Passwörter und Anmelde-Cookies würden im Klartext übertragen. Stattdessen eine der beiden Varianten:

| Variante | Für wen | Wie |
|---|---|---|
| **Cloudflare Tunnel** | Alle Nutzer nur mit Browser, feste Adresse mit HTTPS | Eigene Domain bei Cloudflare, `cloudflared` auf dem Kiosk-PC als Dienst installieren, öffentlichen Hostnamen (z. B. `kiosk.meine-domain.de`) auf `http://localhost:5080` zeigen lassen. Kiosk mit `--local` starten. Optional „Cloudflare Access“ davorschalten (Login per E-Mail-Code). |
| **VPN (Tailscale, WireGuard, FRITZ!Box-VPN)** | Kleiner, fester Personenkreis | Jedes Gerät bekommt die VPN-App und ruft `http://<Kiosk-PC>:5080` auf. Kiosk mit `--lan` starten. |

Beide Varianten funktionieren auch ohne öffentliche IPv4-Adresse (häufig bei Glasfaser/Kabel, „DS-Lite“) und
ohne Portfreigabe im Router. Bei Cloudflare Tunnel verlässt der Datenverkehr verschlüsselt den PC; der Kiosk selbst
bleibt nur lokal erreichbar.

## Betrieb unter Proxmox (Debian-Container)

Der Kiosk läuft auch unter Linux. Empfohlen: unprivilegierter LXC-Container mit Debian 12,
1 CPU-Kern, 1 GB RAM, 4 GB Speicher. Darin laufen Kiosk (systemd-Dienst `kiosk`) und Cloudflare-Tunnel.

1. **Paket bauen (Windows, Projektordner):** `veroeffentlichen-linux.cmd` → `kiosk-linux.tar.gz`.
   Daten mitnehmen (optional, Kiosk vorher beenden):
   `tar -czf kiosk-daten.tar.gz -C "%LOCALAPPDATA%\DigitalerKiosk" .`
2. **Auf den Proxmox-Host kopieren** (PowerShell): `scp kiosk-linux.tar.gz kiosk-daten.tar.gz root@<PROXMOX-IP>:/root/`
3. **In den Container schieben** (Proxmox-Shell, `<CTID>` = Container-Nummer):
   `pct push <CTID> /root/kiosk-linux.tar.gz /root/kiosk-linux.tar.gz` (ebenso `kiosk-daten.tar.gz`)
4. **Im Container installieren** (Konsole des Containers, als root):

       mkdir -p /root/kiosk && tar -xzf /root/kiosk-linux.tar.gz -C /root/kiosk
       bash /root/kiosk/install.sh                          # ohne Datenübernahme
       bash /root/kiosk/install.sh /root/kiosk-daten.tar.gz # mit Datenübernahme

5. **Updates:** neues `kiosk-linux.tar.gz` wie oben hineinkopieren, entpacken, `bash /root/kiosk/install.sh`.
   Daten in `/var/lib/kiosk` bleiben erhalten; die Datenbank wird beim Start automatisch migriert.

| Aufgabe | Befehl im Container |
|---|---|
| Status / Neustart | `systemctl status kiosk` / `systemctl restart kiosk` |
| Meldungen (auch erstes Admin-Passwort) | `journalctl -u kiosk -e` |
| Admin-Passwort zurücksetzen | `systemctl stop kiosk && runuser -u kiosk -- env KIOSK_DATA_DIR=/var/lib/kiosk /opt/kiosk/Kiosk.Host --reset-admin` (Ausgabe merken, mit Strg+C beenden), dann `systemctl start kiosk` |
| Datenordner | `/var/lib/kiosk` (Datenbank, Profilbilder, Sicherungen) |

**Cloudflare Tunnel im Container:** Im Cloudflare-Dashboard beim bestehenden Tunnel unter „Setup Environment“
Debian / 64-bit wählen und die angezeigten Befehle im Container ausführen. Die Route `http://localhost:5080`
bleibt unverändert. Danach den Tunnel-Dienst auf dem Windows-PC entfernen
(`cloudflared.exe service uninstall`, Eingabeaufforderung als Administrator), sonst landen manche Anfragen dort.

## Installation und Updates direkt von GitHub

Einmalig: Projekt in ein **öffentliches** GitHub-Repository hochladen (z. B. `digitaler-kiosk`):

    git init -b main
    git add .
    git commit -m "Digitaler Kiosk"
    git remote add origin https://github.com/<NAME>/digitaler-kiosk.git
    git push -u origin main

Neue Version veröffentlichen: auf GitHub **Releases → Draft a new release**, Tag z. B. `v1.0.0` anlegen,
**Publish release**. GitHub führt den Selbsttest unter Linux aus, baut das Paket und hängt `kiosk-linux.tar.gz`
an das Release an (Fortschritt unter **Actions**, dauert wenige Minuten).

Im Container (als root) installieren oder aktualisieren – derselbe Befehl:

    apt-get update && apt-get install -y curl
    rm -rf /root/kiosk && mkdir -p /root/kiosk && curl -fsSL https://github.com/<NAME>/digitaler-kiosk/releases/latest/download/kiosk-linux.tar.gz | tar -xz -C /root/kiosk && bash /root/kiosk/install.sh

Daten vom Windows-PC zusätzlich übernehmen: `kiosk-daten.tar.gz` wie oben beschrieben in den Container bringen und
den letzten Befehl mit `bash /root/kiosk/install.sh /root/kiosk-daten.tar.gz` beenden.

## Erweiterung Paket 3: Einkaufspreise, Auswertung, Shop-Extras

**Einkaufspreise:** Beim Artikel optional hinterlegen (Admin → Artikel → Bearbeiten). Jede Änderung wird mit Datum
in der Einkaufspreis-Historie gespeichert. Jede Bestellposition merkt sich den Einkaufspreis zum Verkaufszeitpunkt,
Lagerbuchungen (z. B. Schwund) ebenfalls. Spätere Preisänderungen verfälschen alte Auswertungen also nicht.
Die Artikelliste zeigt EK und aktuelle Marge; Angebote unter dem Einkaufspreis werden beim Anlegen gewarnt.

**Auswertung** (Admin → Auswertung): Zeitraum Heute/Woche/Monat/30 Tage/Jahr oder frei, Verlauf in Tagen/Wochen/Monaten.
- Umsatz, Wareneinsatz, Rohgewinn und Marge, Rabatte durch Angebote, Verlust durch Verkauf unter Einkaufspreis,
  Abschreibungen (Schwund, Eigenverbrauch, Inventurdifferenz zum Einkaufspreis) und Ergebnis.
- Diagramme: Verlauf (Umsatz und Rohgewinn), Top 5 und Flop 5 nach Rohgewinn; Tabellen je Artikel und aktuelle Kalkulation.
- Hinweise bei negativer Marge, fehlenden Einkaufspreisen und manuellen Verkaufsbuchungen.
- Export als CSV für Excel, Druckansicht.
- Stornierte Bestellungen zählen nicht. Verkäufe ohne hinterlegten Einkaufspreis zählen zum Umsatz, aber nicht zum Rohgewinn.

**Shop:** Favoriten (♡ auf der Karte, Filter „Favoriten“), Filter „Beliebt“ (meistverkauft der letzten 30 Tage),
auf der Startseite Bereiche „Aktuelle Angebote“ und „Beliebt bei anderen“ (ab 7 Artikeln), Hinweis „Nur noch X verfügbar“,
„Nochmal bestellen“ bei früheren Bestellungen.

**Zeitzone:** Auswertungen und Exporte verwenden deutsche Zeit (Europe/Berlin), auch wenn der Server in UTC läuft.
Änderbar mit der Umgebungsvariablen `KIOSK_TIMEZONE`.

**Migration:** Version 3 ergänzt `Articles.PurchasePrice`, `OrderItems.UnitCost`, `StockMovements.UnitCost` sowie die
Tabellen `PurchasePriceHistory` und `Favorites`. Ältere Bestellungen haben keinen Einkaufspreis.

**Automatischer Test:** Jeder Pull Request wird auf GitHub gebaut, mit dem kompletten Selbsttest geprüft und probehalber
als Linux-Paket erstellt (Reiter „Actions“, Workflow „Test“).

## Erweiterung Paket 4: Lieferanten, Rollen, Version

**Rollen**
- Das erste Admin-Konto (normalerweise `admin`) ist automatisch der **Inhaber** 👑 – auch bei bestehenden Datenbanken.
- Jeder Admin kann unter „Benutzer“ anderen Konten **Admin-Rechte geben**.
- **Entziehen** kann Admin-Rechte nur der Inhaber. Dem Inhaber kann niemand die Rechte nehmen, ihn sperren oder sein Passwort zurücksetzen.
- Andere Admins dürfen weitere Admins nicht sperren oder deren Passwort zurücksetzen – das darf nur der Inhaber.
- Wer Admin-Rechte bekommt oder verliert, wird abgemeldet und meldet sich einfach neu an.

**Lieferanten**
- Unter „Benutzer“ → „Als Lieferant freischalten“. Lieferanten können weiter normal einkaufen und haben zusätzlich den Menüpunkt „Lieferant“.
- Dort können sie **neue Artikel anbieten** (Name, Kategorie, ihr Preis je Stück, Verkaufspreis-Vorschlag, erste Liefermenge), **Lieferungen melden** und **Preisänderungen** für ihre Artikel vorschlagen.
- Nichts davon wirkt sofort: Unter „Lieferanten“ → „Meldungen“ genehmigst du oder lehnst mit Begründung ab. Beim neuen Artikel kannst du Verkaufspreis, Einkaufspreis, Kategorie und Mindestbestand noch anpassen.
- Erst mit der Genehmigung wird der Artikel angelegt bzw. der Bestand gebucht bzw. der Einkaufspreis geändert.
- Jede genehmigte Lieferung erzeugt einen offenen Betrag an den Lieferanten („Abrechnung“), den du einzeln oder mit „Alles bezahlt“ abhakst. Der Lieferant sieht seinen offenen und bezahlten Betrag.

**Version und Easter Egg**
- Unten links steht die Version. Sie kommt aus dem Release-Tag (z. B. `v1.1.0` → „Version 1.1.0“). Ohne Zahl im Tag wird automatisch hochgezählt (`1.0.<Build-Nummer>`).
- 7× schnell auf die Version klicken … 🏓 (Maus oder W/S bzw. ↑/↓, Leertaste = Pause, Esc = Ende).

## Erweiterung Paket 5: Chargen, Kasten/Packung, Bewertungen, Datenschutz

**Einkaufspreis je Lieferung (Chargen)**
- Jeder Wareneingang wird eine eigene **Charge** mit eigenem Einkaufspreis. Der Preis ist mit dem letzten Preis vorbelegt und kann pro Lieferung geändert werden.
- Verkauft und ausgebucht wird immer die **älteste Charge zuerst** (FIFO). Für den Gewinn zählt so genau der Preis der Ware, die verkauft wurde.
- Unter „Lager“ siehst du die Chargen des gewählten Artikels: was noch da ist, zu welchem Preis und welche als Nächstes dran ist.
- Der Einkaufspreis im Artikel-Editor gilt für künftige Lieferungen. Bereits eingebuchte Chargen behalten ihren Preis.
- Beim Update wird der vorhandene Bestand automatisch zur ersten Charge (mit dem bisherigen Einkaufspreis).
- Lieferanten können bei „Lieferung melden“ ihren Preis für genau diese Lieferung angeben.
- Vertippt? In der Chargen-Übersicht „Preis korrigieren“. Das gilt für den Rest der Charge; schon verkaufte Stück behalten in der Auswertung den alten Preis. Die Korrektur wird protokolliert.

**Kasten / Packung einbuchen**
- Unter „Lager“ → Wareneingang → „📦 Kasten / Packung“ gibst du an: Anzahl, Bezeichnung, Stück je Packung und den Gesamtpreis.
- Beispiel: 2 Kästen à 20 Flaschen für 31,98 € ergibt 40 Stück à 0,80 €. Ein Riegel aus einer 24er-Packung für 9,60 € kostet 0,40 €. Marge und Stückpreis werden direkt angezeigt.

**Bewertungen**
- 1–5 Sterne und ein kurzer Kommentar (optional). Bewerten darf nur, wer den Artikel gekauft hat, einmal je Artikel; die Bewertung lässt sich ändern oder löschen.
- Im Shop steht der Durchschnitt und wer zuletzt bewertet hat, mit Profilbild. Ein Klick zeigt alle Bewertungen.
- Bewerten geht im Shop über die Sterne oder unter „Bestellungen“ über „☆ Bewerten“.
- Profilbilder anderer sind nur sichtbar, wenn die Person selbst bewertet hat. Admins können unpassende Bewertungen löschen (wird protokolliert).

**Datenschutzerklärung**
- Link „Datenschutz“ unten links und auf der Anmeldeseite (auch ohne Anmeldung lesbar).
- Der Inhaber bearbeitet sie unter „Einstellungen“ → „Datenschutzerklärung“. Die Vorlage enthält Platzhalter in [eckigen Klammern]. Bitte ausfüllen und prüfen; die Vorlage ist keine Rechtsberatung.
- Gespeichert wird sie als `datenschutz.md` im Datenordner (unter Proxmox `/var/lib/kiosk`).

**Tägliche Sicherung**
- Der Kiosk sichert die Datenbank jeden Tag automatisch nach `backups/taeglich-JJJJMMTT.db` (unter Proxmox `/var/lib/kiosk/backups`).
- Aufbewahrt werden die letzten 14 Tage; ältere tägliche Sicherungen werden gelöscht. Die Sicherungen vor Updates bleiben erhalten.
- Wiederherstellen: Dienst stoppen (`systemctl stop kiosk`), gewünschte Sicherung nach `/var/lib/kiosk/kiosk.db` kopieren, Dienst starten.
- Tipp: Den Ordner `backups` zusätzlich ab und zu außerhalb des Containers sichern (z. B. Proxmox-Backup des Containers).

**Manuelle Verkäufe in der Auswertung**
- Wird im Lager etwas als „Verkauf“ ausgebucht, zählt es in der Auswertung mit (Umsatz zum gerade gültigen Preis, Einkaufspreis aus der ältesten Charge).

**Beliebt**
- „🏆 Beliebt“ zeigt höchstens 5 Artikel: die meistverkauften des laufenden Monats.

**Wünsche**
- Menüpunkt „Wünsche“: Jeder kann sich Produkte wünschen (höchstens 5 offene Wünsche je Person). Der Wunsch erscheint mit Name und Profilbild.
- Andere können Wünsche mit ♡ liken; die meistgelikten stehen oben. Den eigenen Wunsch kann man nicht liken.
- Doppelte Wünsche werden erkannt („gib ihm einfach ein Like“).
- Admins markieren Wünsche als „✓ Erfüllt“ oder löschen unpassende (wird protokolliert). Eigene Wünsche kann jeder selbst löschen.

## Erweiterung Paket 6: Social Hub

Neuer Menüpunkt **„Social Hub“** (für alle) mit Neuigkeiten, Pinnwand, Umfragen und Pong-Bestenliste, dazu die Glocke 🔔 für persönliche Nachrichten.

- **Einen ausgeben 🎁:** Im Shop („🎁 Jemandem ausgeben“), im Social Hub oder im Profil. Bezahlt wird über das eigene Konto, die beschenkte Person bekommt eine Nachricht und holt es am Kiosk ab. Nur wenn man es ankreuzt, erscheint es in den Neuigkeiten.
- **Geburtstage 🎂:** Freiwillig unter Einstellungen → „Profil & Geburtstag“ (nur Tag und Monat). Am Tag erscheint ein Hinweis im Shop und im Social Hub.
- **„Dein Wunsch ist da!“:** Wird ein Wunsch als erfüllt markiert, bekommen die Person mit dem Wunsch und alle, die ihn geliked haben, eine Nachricht.
- **Gemeinschaftsziel 🎯:** Admins legen ein Ziel an (z. B. 200 verkaufte Getränke im Dezember → Eis für alle). Der Fortschrittsbalken steht im Shop und im Social Hub. Wird das Ziel erreicht, bekommen alle eine Nachricht.
- **Umfragen 🗳️:** Admins starten Umfragen mit 2–8 Antworten. Abstimmen ist geheim, es werden nur Summen gezeigt. Die Stimme lässt sich ändern, bis die Umfrage beendet ist.
- **Pinnwand 💬:** Kurze Beiträge (bis 280 Zeichen) mit Reaktionen 👍❤️😂🎉😮. Eigene Beiträge löscht man selbst, Admins können unpassende löschen (protokolliert).
- **Pong-Bestenliste 🏓:** Nach einem Spiel kann man das Ergebnis freiwillig eintragen. Ein 7:0 landet in den Neuigkeiten.
- **Profile & Abzeichen:** Ein Klick auf einen Namen öffnet das Profil. Abzeichen (z. B. Erste Bewertung, Spendierfreudig, Pong-Legende, Wunscherfüller:in) und das Lieblingsprodukt sind nur sichtbar, wenn man sein Profil öffentlich macht.
- **Neuigkeiten:** Neue Artikel, Bewertungen, erfüllte Wünsche, neue Ziele und Umfragen sowie freiwillig gezeigte Geschenke.

**Datenschutz:** Was jemand kauft oder offen hat, wird nie öffentlich gezeigt. Es gibt keine Ranglisten nach Geld oder Menge. Abstimmungen sind geheim, Geburtstag und öffentliches Profil sind freiwillig. Die Vorlage der Datenschutzerklärung ist entsprechend ergänzt.

**Social-Funktionen ein- und ausschalten**
- Admin-Menü → „Social-Funktionen“: Schalter für Bewertungen, Wünsche, Einen ausgeben, Geburtstage, Gemeinschaftsziele, Umfragen, Pinnwand, Pong-Bestenliste, Neuigkeiten sowie Profile & Abzeichen.
- Ausgeschaltet heißt: für Nutzer unsichtbar und auch über die Schnittstelle gesperrt. Vorhandene Daten bleiben erhalten. Jede Änderung wird protokolliert.
- Gespeichert in `features.json` im Datenordner. Sind alle Social-Hub-Funktionen aus, verschwindet der Menüpunkt „Social Hub“.

**Datenschutz im Admin-Menü**
- Die Datenschutzerklärung hat einen eigenen Punkt im Admin-Menü („Datenschutz“). Bearbeiten darf nur der Inhaber, andere Admins sehen sie nur.

**Anzeigename**
- Jeder kann unter „Einstellungen“ → „Anzeigename“ seinen Anzeigenamen ändern (2–40 Zeichen, nicht der Name einer anderen Person).
- Der Benutzername zum Anmelden bleibt. In den Bestellungen beim Admin steht weiterhin der Benutzername, der Anzeigename klein daneben.

**Aufgeräumte Admin-Seitenleiste**
- Die Admin-Seitenleiste ist in Gruppen eingeteilt: „Sortiment“, „Verkauf & Geld“ und „Menschen“, ganz unten „Einstellungen“.
- Unter „Einstellungen“ liegen als Unterpunkte: Mein Konto, Social-Funktionen, Datenschutz und Protokoll.
- „Treffpunkt“ heißt jetzt „Social Hub“.

## Erweiterung Paket 7: Kiosk-Tablet und App

**Kiosk-Tablet (Selbstbedienung am Kiosk)**
- Auf einem Tablet oder alten Laptop am Kiosk `https://<deine-domain>/tablet` öffnen und einmalig mit Admin-Benutzername und Passwort einrichten.
- Kund:innen legen im Kiosk unter Einstellungen → „Tablet-PIN“ eine 4–6-stellige PIN fest. Nur wer eine PIN hat, erscheint am Tablet.
- Am Tablet: Namen antippen, PIN eingeben, Artikel antippen, „Jetzt buchen“. Gebucht wird wie eine normale Bestellung auf die offenen Zahlungen.
- Sicherheit:
  - Nach jeder Bestellung und nach 60 Sekunden ohne Eingabe wird automatisch abgemeldet.
  - 5 falsche PINs sperren die PIN für 5 Minuten.
  - Einfache PINs wie 1111 oder 1234 sind nicht erlaubt.
- Verwaltung: Einstellungen → „📱 Tablets“ zeigt die eingerichteten Geräte, dort lassen sie sich entfernen. Unter „Benutzer“ kann ein Admin eine PIN löschen.

**Als App installieren**
- Der Kiosk lässt sich wie eine App auf den Startbildschirm legen, mit eigenem Symbol und ohne Browserleiste:
  - Android/Chrome: Menü → „App installieren“
  - iPhone: Teilen → „Zum Home-Bildschirm“
  - PC: Symbol in der Adressleiste
- Unter Einstellungen → „📲 Als App installieren“ steht die passende Anleitung, wo möglich mit Knopf.
- Das Tablet lässt sich ebenso installieren und läuft dann im Vollbild. Ohne Verbindung erscheint eine Hinweisseite statt eines Fehlers.

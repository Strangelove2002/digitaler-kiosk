// Selbsttest: Geschäftslogik, Migration, Profilbild und Rechte über echte HTTP-Aufrufe.
// Läuft gegen eine temporäre Datenbank und einen Testserver auf Port 5199 (nur localhost).
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kiosk.Core;
using Kiosk.Core.Models;
using Kiosk.Core.Services;
using Kiosk.Data;
using Kiosk.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Kiosk.Web;
using SkiaSharp;

var path = Path.Combine(Path.GetTempPath(), $"kiosk-smoke-{Guid.NewGuid():N}.db");
var factory = new KioskDbContextFactory(DatabaseBootstrapper.BuildOptions(path));
var passwords = new PasswordService();
var failures = 0;

void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "OK   " : "FEHLER")} {name}");
    if (!ok) failures++;
}

await using (var db = factory.CreateDbContext())
{
    var pw = await DatabaseBootstrapper.InitializeAsync(db, passwords);
    Check("Admin-Erststart liefert Einmalpasswort", pw is not null);
}

var options = new KioskOptions();
var articles = new ArticleService(factory);
var stock = new StockService(factory, options);
var orders = new OrderService(factory, options);
var users = new UserService(factory, passwords);

var cats = await articles.GetCategoriesAsync();
var art = await articles.CreateAsync(new ArticleInput("Schokoriegel", cats[0].Id, 2.00m, 3, 10), "admin");
Check("Artikel angelegt (Bestand 10)", art.Ok && art.Value!.Stock == 10);
var artId = art.Value!.Id;

Check("Angebotspreis über Normalpreis wird abgelehnt", !(await articles.SetSaleAsync(artId, 2.50m, true, null, null, "admin")).Ok);
Check("Angebot 1,50 gesetzt", (await articles.SetSaleAsync(artId, 1.50m, true, null, null, "admin")).Ok);

var cust = await users.CreateCustomerAsync("anna", "Anna", "admin");
Check("Kunde angelegt", cust.Ok);
Check("Login mit Startpasswort", (await users.AuthenticateAsync("anna", cust.Value!.InitialPassword)).Ok);
Check("Login mit falschem Passwort scheitert", !(await users.AuthenticateAsync("anna", "falsch")).Ok);
var userId = cust.Value.User.Id;

var o1 = await orders.PlaceOrderAsync(userId, new[] { new CartLine(artId, 3) });
Check("Bestellung 3 Stück: Summe 4,50 / Rabatt 1,50", o1.Ok && o1.Value!.Total == 4.50m && o1.Value.DiscountTotal == 1.50m);
Check("Bestand nach Bestellung = 7", (await articles.ListAsync()).First(a => a.Id == artId).Stock == 7);

var o2 = await orders.PlaceOrderAsync(userId, new[] { new CartLine(artId, 8) });
Check("Überverkauf (8 von 7) wird abgelehnt", !o2.Ok);

Check("Ausbuchen Schwund 5 klappt", (await stock.BookAsync(artId, MovementType.Schwund, 5, "Bruch", "admin")).Ok);
Check("Ausbuchen über Bestand hinaus wird abgelehnt", !(await stock.BookAsync(artId, MovementType.Schwund, 99, null, "admin")).Ok);
Check("Niedriger Bestand wird gemeldet", (await articles.GetLowStockAsync()).Any(a => a.Id == artId));

Check("Storno der Bestellung klappt", (await orders.UpdateStatusAsync(o1.Value!.Id, OrderStatus.Storniert, "admin")).Ok);
Check("Bestand nach Storno = 5", (await articles.ListAsync()).First(a => a.Id == artId).Stock == 5);
Check("Stornierte Bestellung kann nicht mehr geändert werden",
    !(await orders.UpdateStatusAsync(o1.Value.Id, OrderStatus.Erledigt, "admin")).Ok);

Check("Lagerbewegungen vorhanden (>= 4)", (await stock.GetMovementsAsync(artId)).Count >= 4);

await using (var db2 = factory.CreateDbContext())
{
    Check("Audit-Log hat Einträge", await db2.AuditLog.CountAsync() > 5);
    var entry = await db2.AuditLog.FirstAsync();
    entry.Details = "manipuliert";
    var blocked = false;
    try { await db2.SaveChangesAsync(); } catch (InvalidOperationException) { blocked = true; }
    Check("Audit-Log lässt sich nicht verändern", blocked);
}


// =====================================================================
// Paket 1: Migration bestehender Datenbanken
// =====================================================================
Console.WriteLine("\n--- Migration ---");
var oldPath = Path.Combine(Path.GetTempPath(), $"kiosk-migr-{Guid.NewGuid():N}.db");
var oldFactory = new KioskDbContextFactory(DatabaseBootstrapper.BuildOptions(oldPath));
await using (var db = oldFactory.CreateDbContext()) await DatabaseBootstrapper.InitializeAsync(db, passwords);
{
    var oldArticles = new ArticleService(oldFactory);
    await oldArticles.CreateAsync(new ArticleInput("Altbestand", (await oldArticles.GetCategoriesAsync())[0].Id, 1m, 0, 7), "admin");
}
SqliteConnection.ClearAllPools();
await using (var con = new SqliteConnection($"Data Source={oldPath}"))
{
    // Zustand vor Paket 1 nachstellen: Spalten fehlen, Version 0
    await con.OpenAsync();
    await using var cmd = con.CreateCommand();
    cmd.CommandText = """
        ALTER TABLE Users DROP COLUMN Theme; ALTER TABLE Users DROP COLUMN AvatarFile; ALTER TABLE Users DROP COLUMN CreditLimit;
        DROP TABLE PaymentAllocations; DROP TABLE Payments; DROP TABLE DebtAdjustments;
        ALTER TABLE Articles DROP COLUMN PurchasePrice; ALTER TABLE OrderItems DROP COLUMN UnitCost;
        ALTER TABLE StockMovements DROP COLUMN UnitCost; DROP TABLE PurchasePriceHistory; DROP TABLE Favorites;
        DROP TABLE SupplierPayables; DROP TABLE SupplierRequests;
        ALTER TABLE Users DROP COLUMN IsOwner; ALTER TABLE Users DROP COLUMN IsSupplier;
        DROP TABLE StockBatches; DROP TABLE Ratings; ALTER TABLE StockMovements DROP COLUMN UnitPrice;
        DROP TABLE WishLikes; DROP TABLE Wishes;
        DROP TABLE Notifications; DROP TABLE Activities; DROP TABLE Goals; DROP TABLE PollVotes; DROP TABLE PollOptions;
        DROP TABLE Polls; DROP TABLE PostReactions; DROP TABLE Posts; DROP TABLE PongResults;
        ALTER TABLE Users DROP COLUMN BirthMonth; ALTER TABLE Users DROP COLUMN BirthDay; ALTER TABLE Users DROP COLUMN PublicProfile;
        ALTER TABLE Orders DROP COLUMN GiftMessage;
        DROP TABLE TabletDevices; ALTER TABLE Users DROP COLUMN PinHash; ALTER TABLE Users DROP COLUMN PinFailures;
        PRAGMA user_version = 0;
        """;
    await cmd.ExecuteNonQueryAsync();
}
SqliteConnection.ClearAllPools();

var migLog = new List<string>();
string? secondInit;
await using (var db = oldFactory.CreateDbContext())
    secondInit = await DatabaseBootstrapper.InitializeAsync(db, passwords, migLog.Add);
Check("Migration: alte Datenbank wird aktualisiert", migLog.Any(l => l.Contains("Version 0")));
Check("Migration: bestehende Daten bleiben (kein neuer Admin)", secondInit is null);

await using (var con = new SqliteConnection($"Data Source={oldPath}"))
{
    await con.OpenAsync();
    await using var cmd = con.CreateCommand();
    cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Users') WHERE name IN ('Theme','AvatarFile','CreditLimit')";
    Check("Migration: neue Spalten vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 3);
    cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('Payments','PaymentAllocations','DebtAdjustments')";
    Check("Migration: neue Tabellen für Zahlungen vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 3);
    cmd.CommandText = """
        SELECT (SELECT COUNT(*) FROM pragma_table_info('Articles') WHERE name = 'PurchasePrice')
             + (SELECT COUNT(*) FROM pragma_table_info('OrderItems') WHERE name = 'UnitCost')
             + (SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name = 'UnitCost')
             + (SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('PurchasePriceHistory','Favorites'))
        """;
    Check("Migration: Einkaufspreise und Favoriten vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 5);
    cmd.CommandText = """
        SELECT (SELECT COUNT(*) FROM pragma_table_info('Users') WHERE name IN ('IsOwner','IsSupplier'))
             + (SELECT COUNT(*) FROM pragma_table_info('Articles') WHERE name = 'SupplierId')
             + (SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('SupplierRequests','SupplierPayables'))
        """;
    Check("Migration: Lieferanten-Spalten und -Tabellen vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 5);
    cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('StockBatches','Ratings')";
    Check("Migration: Chargen- und Bewertungstabellen vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 2);
    cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('StockMovements') WHERE name = 'UnitPrice'";
    Check("Migration: Verkaufspreis bei Lagerbewegungen vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1);
    cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('Wishes','WishLikes')";
    Check("Migration: Wunschliste vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 2);
    cmd.CommandText = """
        SELECT (SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN
                ('Notifications','Activities','Goals','Polls','PollOptions','PollVotes','Posts','PostReactions','PongResults'))
             + (SELECT COUNT(*) FROM pragma_table_info('Users') WHERE name IN ('BirthMonth','BirthDay','PublicProfile','FavoriteArticleId'))
             + (SELECT COUNT(*) FROM pragma_table_info('Orders') WHERE name IN ('GiftToUserId','GiftMessage'))
        """;
    Check("Migration: Social Hub-Tabellen und -Spalten vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 15);
    cmd.CommandText = "SELECT (SELECT COUNT(*) FROM sqlite_master WHERE name = 'TabletDevices') + (SELECT COUNT(*) FROM pragma_table_info('Users') WHERE name IN ('PinHash','PinFailures','PinLockedUntil'))";
    Check("Migration: Tablet-Tabelle und PIN-Spalten vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 4);
    cmd.CommandText = "SELECT COALESCE(SUM(Remaining), 0) FROM StockBatches";
    Check("Migration: vorhandener Bestand wird zur ersten Charge (7 Stück)", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 7);
    cmd.CommandText = "SELECT COUNT(*) FROM Users WHERE IsOwner = 1 AND Role = 1";
    Check("Migration: bestehender Admin wird Inhaber", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1);
    cmd.CommandText = "PRAGMA user_version";
    Check("Migration: Versionsnummer aktuell", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == SchemaMigrator.LatestVersion);
    cmd.CommandText = "SELECT COUNT(*) FROM Users WHERE Username = 'admin'";
    Check("Migration: Admin-Konto noch vorhanden", Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1);
}
var backupLine = migLog.FirstOrDefault(l => l.Contains("Sicherung: "));
var backupFile = backupLine?.Split("Sicherung: ")[1].Trim();
Check("Migration: Sicherung vor dem Update angelegt", backupFile is not null && File.Exists(backupFile));

var migLog2 = new List<string>();
await using (var db = oldFactory.CreateDbContext()) await DatabaseBootstrapper.InitializeAsync(db, passwords, migLog2.Add);
Check("Migration: zweiter Start ändert nichts", migLog2.Count == 0);
SqliteConnection.ClearAllPools();
foreach (var f in new[] { oldPath, oldPath + "-wal", oldPath + "-shm", backupFile })
    try { if (f is not null) File.Delete(f); } catch { /* egal */ }

// =====================================================================
// Paket 1: Darstellung und Profilbild
// =====================================================================
Console.WriteLine("\n--- Darstellung und Profilbild ---");
Check("Darstellung wird gespeichert",
    (await users.SetThemeAsync(userId, ThemePreference.Dark)).Ok && (await users.GetAsync(userId))!.Theme == ThemePreference.Dark);

static byte[] MakeImage(int w, int hgt, SKEncodedImageFormat fmt = SKEncodedImageFormat.Png)
{
    using var bmp = new SKBitmap(w, hgt);
    using (var c = new SKCanvas(bmp)) c.Clear(SKColors.CornflowerBlue);
    using var img = SKImage.FromBitmap(bmp);
    using var data = img.Encode(fmt, 90);
    return data.ToArray();
}
static (int W, int H) Dim(byte[] bytes)
{
    using var b = SKBitmap.Decode(bytes);
    return b is null ? (0, 0) : (b.Width, b.Height);
}

var processed = AvatarStore.Process(MakeImage(600, 400));
Check("Profilbild: PNG wird auf 256×256 zugeschnitten", processed.Ok && Dim(processed.Value!) == (256, 256));
Check("Profilbild: JPG wird angenommen", AvatarStore.Process(MakeImage(300, 500, SKEncodedImageFormat.Jpeg)).Ok);
Check("Profilbild: WebP wird angenommen", AvatarStore.Process(MakeImage(300, 300, SKEncodedImageFormat.Webp)).Ok);
Check("Profilbild: Text als .png wird abgelehnt", !AvatarStore.Process(Encoding.UTF8.GetBytes("<script>alert(1)</script>")).Ok);
var fakePng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(Enumerable.Repeat((byte)0x41, 500)).ToArray();
Check("Profilbild: kaputte Datei mit PNG-Kennung wird abgelehnt", !AvatarStore.Process(fakePng).Ok);
Check("Profilbild: über 2 MB wird abgelehnt", !AvatarStore.Process(new byte[AvatarStore.MaxBytes + 1]).Ok);


// =====================================================================
// Paket 2: Schulden, Teilzahlungen, Korrekturen, Limit
// =====================================================================
Console.WriteLine("\n--- Offene Zahlungen ---");
var debts = new DebtService(factory);
var water = (await articles.CreateAsync(new ArticleInput("Wasser", cats[0].Id, 2.00m, 0, 100), "admin")).Value!;
var benAccount = (await users.CreateCustomerAsync("ben", "Ben", "admin")).Value!;
var benId = benAccount.User.Id;
async Task<DebtAccount> Acc() => (await debts.GetAccountAsync(benId))!;
static DebtItem OrderItemOf(DebtAccount a, int orderId) => a.Items.First(i => i.Kind == "order" && i.Id == orderId);

var b1 = (await orders.PlaceOrderAsync(benId, new[] { new CartLine(water.Id, 2) })).Value!;   // 4,00
var b2 = (await orders.PlaceOrderAsync(benId, new[] { new CartLine(water.Id, 3) })).Value!;   // 6,00
var acc = await Acc();
Check("Offene Zahlungen: zwei Bestellungen = 10,00 offen", acc.Balance == 10.00m && acc.Items.Count(i => i.Rest > 0) == 2);

Check("Zahlung 5,00 wird verbucht", (await debts.RecordPaymentAsync(benId, 5m, PaymentMethod.Bar, null, "admin")).Ok);
acc = await Acc();
Check("Teilzahlung: älteste Bestellung zuerst bezahlt", OrderItemOf(acc, b1.Id).Paid == 4m && OrderItemOf(acc, b1.Id).Rest == 0m);
Check("Teilzahlung: zweite Bestellung 1,00 bezahlt, Rest 5,00", OrderItemOf(acc, b2.Id).Paid == 1m && OrderItemOf(acc, b2.Id).Rest == 5m && acc.Balance == 5m);

Check("Posten als bezahlt markieren", (await debts.MarkItemPaidAsync(benId, "order", b2.Id, PaymentMethod.PayPal, "admin")).Ok);
acc = await Acc();
Check("Danach nichts mehr offen", acc.Balance == 0m && acc.Items.All(i => i.Rest == 0m));
Check("Bereits bezahlter Posten kann nicht nochmal bezahlt werden", !(await debts.MarkItemPaidAsync(benId, "order", b2.Id, PaymentMethod.Bar, "admin")).Ok);

Check("Überzahlung 3,00 wird Guthaben",
    (await debts.RecordPaymentAsync(benId, 3m, PaymentMethod.Bar, null, "admin")).Ok && (await Acc()).Credit == 3m);
var b3 = (await orders.PlaceOrderAsync(benId, new[] { new CartLine(water.Id, 1) })).Value!;   // 2,00
acc = await Acc();
Check("Guthaben wird mit neuer Bestellung verrechnet", OrderItemOf(acc, b3.Id).Rest == 0m && acc.Credit == 1m && acc.Balance == -1m);

Check("Nachbelastung ohne Begründung abgelehnt", !(await debts.AddChargeAsync(benId, 2.5m, "", "admin")).Ok);
Check("Nachbelastung mit Begründung", (await debts.AddChargeAsync(benId, 2.5m, "Pfand vergessen", "admin")).Ok);
Check("Offener Betrag nach Nachbelastung 1,50", (await Acc()).Balance == 1.5m);
Check("Gutschrift ohne Begründung abgelehnt", !(await debts.RecordPaymentAsync(benId, 1m, PaymentMethod.Gutschrift, null, "admin")).Ok);
Check("Negativer Betrag abgelehnt", !(await debts.RecordPaymentAsync(benId, -5m, PaymentMethod.Bar, null, "admin")).Ok);

var overpay = (await Acc()).Payments.First(p => p.Amount == 3m);
Check("Zahlung stornieren ohne Begründung abgelehnt", !(await debts.ReversePaymentAsync(overpay.Id, "", "admin")).Ok);
Check("Zahlung stornieren mit Begründung", (await debts.ReversePaymentAsync(overpay.Id, "doppelt erfasst", "admin")).Ok);
Check("Nach Storno der Zahlung 4,50 offen", (await Acc()).Balance == 4.5m);

Check("Storno einer offenen Bestellung senkt den offenen Betrag",
    (await orders.UpdateStatusAsync(b3.Id, OrderStatus.Storniert, "admin")).Ok && (await Acc()).Balance == 2.5m);
Check("Storno einer bezahlten Bestellung", (await orders.UpdateStatusAsync(b1.Id, OrderStatus.Storniert, "admin")).Ok);
acc = await Acc();
Check("… Geld wird umverteilt: alles bezahlt, 1,50 Guthaben", acc.Balance == -1.5m && acc.Credit == 1.5m && acc.Items.All(i => i.Rest == 0m));

Check("Limit 3,00 setzen", (await debts.SetCreditLimitAsync(benId, 3m, "admin")).Ok);
Check("Bestellung über dem Limit wird gesperrt", !(await orders.PlaceOrderAsync(benId, new[] { new CartLine(water.Id, 3) })).Ok);
Check("Bestellung im Limit klappt", (await orders.PlaceOrderAsync(benId, new[] { new CartLine(water.Id, 2) })).Ok);

var overview = await debts.GetOverviewAsync();
Check("Übersicht: Ben mit 2,50 offen", overview.Any(o => o.Username == "ben" && o.Balance == 2.5m && o.CreditLimit == 3m));
var cashbook = await debts.GetPaymentsAsync(null, null);
Check("Kassenbuch enthält alle Zahlungen inkl. Storno", cashbook.Count(c => c.Username == "ben") == 3 && cashbook.Any(c => c.Payment.IsReversed));

// Admin trägt Schulden manuell ein und setzt alles auf bezahlt
var manualEntry = await orders.PlaceOrderForUserAsync(benId, new[] { new CartLine(water.Id, 5) }, "admin");
Check("Admin trägt Artikel-Entnahme ein (Limit gilt dabei nicht)", manualEntry.Ok);
Check("… Betrag steht offen (12,50)", (await Acc()).Balance == 12.5m);
Check("… Bestand wird abgebucht (90)", (await articles.ListAsync()).First(x => x.Id == water.Id).Stock == 90);
Check("Alles als bezahlt markieren",
    (await debts.PayAllAsync(benId, PaymentMethod.Bar, null, "admin")).Ok && (await Acc()).Balance == 0m && (await Acc()).Items.All(i => i.Rest == 0m));
Check("„Alles bezahlt“ ohne offenen Betrag wird abgelehnt", !(await debts.PayAllAsync(benId, PaymentMethod.Bar, null, "admin")).Ok);
Check("Freier Betrag (Übertrag) eintragen", (await debts.AddChargeAsync(benId, 2.5m, "Übertrag alte Strichliste", "admin")).Ok && (await Acc()).Balance == 2.5m);


// =====================================================================
// Paket 3: Einkaufspreise und Gewinn-/Verlust-Auswertung (eigene Datenbank, damit die Zahlen exakt sind)
// =====================================================================
Console.WriteLine("\n--- Einkaufspreise und Auswertung ---");
var repPath = Path.Combine(Path.GetTempPath(), $"kiosk-report-{Guid.NewGuid():N}.db");
var repFactory = new KioskDbContextFactory(DatabaseBootstrapper.BuildOptions(repPath));
await using (var db = repFactory.CreateDbContext()) await DatabaseBootstrapper.InitializeAsync(db, passwords);
var rArticles = new ArticleService(repFactory);
var rOrders = new OrderService(repFactory, options);
var rStock = new StockService(repFactory, options);
var rUsers = new UserService(repFactory, passwords);
var reports = new ReportService(repFactory);
var favs = new FavoriteService(repFactory);
var rCat = (await rArticles.GetCategoriesAsync())[0].Id;

Check("Einkaufspreis negativ wird abgelehnt", !(await rArticles.CreateAsync(new ArticleInput("X", rCat, 1m, 0, 0, -1m), "admin")).Ok);
var chips = (await rArticles.CreateAsync(new ArticleInput("Chips", rCat, 2.00m, 0, 3, 1.20m), "admin")).Value!;
var gum = (await rArticles.CreateAsync(new ArticleInput("Kaugummi", rCat, 1.00m, 0, 10), "admin")).Value!;
var cleo = (await rUsers.CreateCustomerAsync("cleo", "Cleo", "admin")).Value!.User.Id;
var dana = (await rUsers.CreateCustomerAsync("dana", "Dana", "admin")).Value!.User.Id;

var r1 = (await rOrders.PlaceOrderAsync(cleo, new[] { new CartLine(chips.Id, 3) })).Value!;     // 6,00 / EK 3,60
Check("Bestellposition merkt sich den Einkaufspreis", r1.Items[0].UnitCost == 1.20m);
Check("Einkaufspreis ändern",
    (await rArticles.UpdateAsync(chips.Id, new ArticleInput("Chips", rCat, 2.00m, 0, 0, 1.50m), "admin")).Ok);
Check("Einkaufspreis-Historie hat 2 Einträge", (await rArticles.GetPurchaseHistoryAsync(chips.Id)).Count == 2);
// Neue Charge zum neuen Einkaufspreis (seit Paket 5 zählt der Preis der tatsächlich verkauften Charge)
await rStock.BookAsync(chips.Id, MovementType.Wareneingang, 17, "Nachlieferung", "admin");
Check("Angebot unter Einkaufspreis ist erlaubt", (await rArticles.SetSaleAsync(chips.Id, 1.40m, true, null, null, "admin")).Ok);
await rOrders.PlaceOrderAsync(cleo, new[] { new CartLine(chips.Id, 2) });                          // 2,80 / EK 3,00
await rOrders.PlaceOrderAsync(dana, new[] { new CartLine(gum.Id, 1) });                            // 1,00 ohne EK
var r4 = (await rOrders.PlaceOrderAsync(dana, new[] { new CartLine(chips.Id, 1) })).Value!;
await rOrders.UpdateStatusAsync(r4.Id, OrderStatus.Storniert, "admin");                            // zählt nicht
await rStock.BookAsync(chips.Id, MovementType.Schwund, 2, "Tüte geplatzt", "admin");               // 2 × 1,50 Abschreibung

var rep = await reports.GetProfitReportAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
Check("Auswertung: Umsatz 9,80 (Storno zählt nicht)", rep.Revenue == 9.80m && rep.Orders == 3 && rep.ItemsSold == 6);
Check("Auswertung: Wareneinsatz 6,60 mit damaligem EK", rep.Cost == 6.60m);
Check("Auswertung: Rohgewinn 2,20 und Marge 25 %", rep.GrossProfit == 2.20m && rep.MarginPercent == 25.0m);
Check("Auswertung: Rabatte durch Angebote 1,20", rep.DiscountGiven == 1.20m);
Check("Auswertung: Verlust unter Einkaufspreis 0,20", rep.LossBelowCost == 0.20m);
Check("Auswertung: Abschreibung Schwund 3,00", rep.WriteOff == 3.00m);
Check("Auswertung: Ergebnis -0,80", rep.NetResult == -0.80m);
Check("Auswertung: 1 Stück ohne Einkaufspreis gemeldet", rep.ItemsWithoutCost == 1 && rep.Notes.Any(n => n.Contains("keinen Einkaufspreis")));
Check("Auswertung: Chips mit negativer Marge erkannt",
    rep.Calculation.Any(c => c.ArticleId == chips.Id && c.NegativeMargin && c.Margin == -0.10m));
var chipsRow = rep.Articles.First(a => a.ArticleId == chips.Id);
Check("Auswertung je Artikel: Chips 5 Stück, Rohgewinn 2,20", chipsRow.Quantity == 5 && chipsRow.GrossProfit == 2.20m && chipsRow.WriteOff == 3.00m);
Check("Auswertung: Verlauf ergibt dieselbe Summe", rep.Buckets.Sum(b => b.Revenue) == rep.Revenue);
Check("Bestseller: Chips vor Kaugummi", (await reports.GetBestsellerIdsAsync()).FirstOrDefault() == chips.Id);
Check("Bestseller: höchstens 5, nur aus dem laufenden Monat",
    (await reports.GetBestsellerIdsAsync()).Count <= 5 && (await reports.GetBestsellerIdsAsync(utcNow: DateTime.UtcNow.AddMonths(1).AddDays(5))).Count == 0);
await rStock.BookAsync(chips.Id, MovementType.Verkauf, 2, "bar verkauft", "admin");             // 2 × 1,40 (Angebot), EK 1,50
var rep2 = await reports.GetProfitReportAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
Check("Manueller Lager-Verkauf zählt: Umsatz 12,60, 8 Stück, davon 2 manuell, weiter 3 Bestellungen",
    rep2.Revenue == 12.60m && rep2.ItemsSold == 8 && rep2.ManualSales == 2 && rep2.Orders == 3);
Check("… Wareneinsatz 9,60 und Verlust unter EK 0,40", rep2.Cost == 9.60m && rep2.LossBelowCost == 0.40m);
Check("… im Artikel und im Verlauf enthalten, kein alter Hinweis mehr",
    rep2.Articles.First(a => a.ArticleId == chips.Id).Quantity == 7 && rep2.Buckets.Sum(b => b.Revenue) == rep2.Revenue
    && !rep2.Notes.Any(n => n.Contains("nicht im Umsatz")));

Check("Favorit setzen", await favs.SetAsync(cleo, gum.Id, true) && await favs.SetAsync(cleo, gum.Id, true));
Check("Favoriten gelten nur für den eigenen Nutzer",
    (await favs.ListAsync(cleo)).SequenceEqual(new[] { gum.Id }) && (await favs.ListAsync(dana)).Count == 0);
Check("Favorit entfernen", await favs.SetAsync(cleo, gum.Id, false) && (await favs.ListAsync(cleo)).Count == 0);
Check("Favorit für unbekannten Artikel abgelehnt", !await favs.SetAsync(cleo, 99999, true));
SqliteConnection.ClearAllPools();
foreach (var f in new[] { repPath, repPath + "-wal", repPath + "-shm" })
    try { File.Delete(f); } catch { /* egal */ }

// =====================================================================
// Paket 4: Rollen (Inhaber / Admin) und Lieferanten (eigene Datenbank)
// =====================================================================
Console.WriteLine("\n--- Rollen und Lieferanten ---");
var supPath = Path.Combine(Path.GetTempPath(), $"kiosk-sup-{Guid.NewGuid():N}.db");
var supFactory = new KioskDbContextFactory(DatabaseBootstrapper.BuildOptions(supPath));
await using (var db = supFactory.CreateDbContext()) await DatabaseBootstrapper.InitializeAsync(db, passwords);
var sArticles = new ArticleService(supFactory);
var sStock = new StockService(supFactory, options);
var sUsers = new UserService(supFactory, passwords);
var sup = new SupplierService(supFactory, sArticles, sStock);
var sCat = (await sArticles.GetCategoriesAsync())[0].Id;

var owner = (await sUsers.ListAsync(UserRole.Admin)).Single();
Check("Rollen: Erst-Admin ist Inhaber", owner.IsOwner);
var eva = (await sUsers.CreateCustomerAsync("eva", "Eva", "admin")).Value!.User.Id;
var finn = (await sUsers.CreateCustomerAsync("finn", "Finn", "admin")).Value!.User.Id;
Check("Rollen: Kunde kann keine Admin-Rechte vergeben", !(await sUsers.SetAdminAsync(eva, finn, true)).Ok);
Check("Rollen: Inhaber macht Eva zum Admin",
    (await sUsers.SetAdminAsync(owner.Id, eva, true)).Ok && (await sUsers.GetAsync(eva))!.Role == UserRole.Admin);
Check("Rollen: Admin Eva macht Finn zum Admin", (await sUsers.SetAdminAsync(eva, finn, true)).Ok);
Check("Rollen: Admin Eva kann Finn die Rechte nicht entziehen",
    !(await sUsers.SetAdminAsync(eva, finn, false)).Ok && (await sUsers.GetAsync(finn))!.Role == UserRole.Admin);
Check("Rollen: niemand kann dem Inhaber die Rechte entziehen",
    !(await sUsers.SetAdminAsync(eva, owner.Id, false)).Ok && !(await sUsers.SetAdminAsync(owner.Id, owner.Id, false)).Ok);
Check("Rollen: Inhaber kann nicht gesperrt werden", !(await sUsers.SetLockedAsync(owner.Id, true, "eva")).Ok);
Check("Rollen: Admin darf Inhaber und andere Admins nicht verwalten",
    !(await sUsers.CanManageAsync(eva, owner.Id)).Ok && !(await sUsers.CanManageAsync(eva, finn)).Ok);
Check("Rollen: Inhaber darf Admins verwalten", (await sUsers.CanManageAsync(owner.Id, finn)).Ok);
Check("Rollen: Inhaber entzieht Finn die Admin-Rechte",
    (await sUsers.SetAdminAsync(owner.Id, finn, false)).Ok && (await sUsers.GetAsync(finn))!.Role == UserRole.Customer);

var lea = (await sUsers.CreateCustomerAsync("lea", "Lea", "admin")).Value!.User.Id;
var max = (await sUsers.CreateCustomerAsync("max", "Max", "admin")).Value!.User.Id;
SupplierRequestInput NewArt(string name, decimal cost, decimal vk, int qty) =>
    new(SupplierRequestType.NewArticle, null, name, sCat, vk, cost, qty, null);
Check("Lieferant: ohne Freischaltung keine Meldung", !(await sup.SubmitAsync(lea, NewArt("Mate", 1.10m, 2.00m, 24))).Ok);
await sUsers.SetSupplierAsync(lea, true, "admin");
await sUsers.SetSupplierAsync(max, true, "admin");
var nr = await sup.SubmitAsync(lea, NewArt("Mate", 1.10m, 2.00m, 24));
Check("Lieferant: neuen Artikel vorschlagen", nr.Ok);
Check("… ohne Genehmigung nicht im Shop", !(await sArticles.ListAsync()).Any(a => a.Name == "Mate"));
Check("… gleiche Meldung doppelt wird abgelehnt", !(await sup.SubmitAsync(lea, NewArt("Mate", 1.10m, 2.00m, 24))).Ok);
Check("… ohne Einkaufspreis abgelehnt", !(await sup.SubmitAsync(lea, NewArt("Cola", 0m, 2.00m, 1))).Ok);
Check("Genehmigen (VK auf 2,20 angepasst)", (await sup.ApproveAsync(nr.Value!.Id, new ApprovalInput(2.20m, null, null, 3, "willkommen"), "admin")).Ok);
var mate = (await sArticles.ListAsync()).Single(a => a.Name == "Mate");
Check("… Artikel aktiv, Lieferant Lea, Bestand 24, VK 2,20, EK 1,10",
    mate.IsActive && mate.SupplierId == lea && mate.Stock == 24 && mate.Price == 2.20m && mate.PurchasePrice == 1.10m);
var leaPay = await sup.GetPayablesAsync(lea);
Check("… Abrechnung: 24 × 1,10 = 26,40 offen", leaPay.Count == 1 && leaPay[0].Payable.Amount == 26.40m && !leaPay[0].Payable.IsPaid);
Check("… zweimal genehmigen geht nicht", !(await sup.ApproveAsync(nr.Value.Id, new ApprovalInput(null, null, null, null, null), "admin")).Ok);
Check("… Artikel nur einmal angelegt", (await sArticles.ListAsync()).Count(a => a.Name == "Mate") == 1);

var pc = await sup.SubmitAsync(lea, new SupplierRequestInput(SupplierRequestType.PriceChange, mate.Id, null, null, null, 1.25m, null, "teurer"));
Check("Preisänderung melden", pc.Ok);
Check("… Einkaufspreis bleibt bis zur Genehmigung", (await sArticles.ListAsync()).Single(a => a.Id == mate.Id).PurchasePrice == 1.10m);
Check("Preisänderung genehmigen", (await sup.ApproveAsync(pc.Value!.Id, new ApprovalInput(null, null, null, null, null), "admin")).Ok);
Check("… Einkaufspreis 1,25 und Historie ergänzt",
    (await sArticles.ListAsync()).Single(a => a.Id == mate.Id).PurchasePrice == 1.25m && (await sArticles.GetPurchaseHistoryAsync(mate.Id)).Count >= 2);

var dl = await sup.SubmitAsync(lea, new SupplierRequestInput(SupplierRequestType.Delivery, mate.Id, null, null, null, null, 12, null));
Check("Lieferung melden", dl.Ok);
Check("Ablehnen ohne Grund geht nicht", !(await sup.RejectAsync(dl.Value!.Id, "", "admin")).Ok);
Check("Ablehnen mit Grund", (await sup.RejectAsync(dl.Value.Id, "falsche Menge", "admin")).Ok);
Check("… Bestand bleibt 24, keine neue Abrechnung",
    (await sArticles.ListAsync()).Single(a => a.Id == mate.Id).Stock == 24 && (await sup.GetPayablesAsync(lea)).Count == 1);
var dl2 = await sup.SubmitAsync(lea, new SupplierRequestInput(SupplierRequestType.Delivery, mate.Id, null, null, null, null, 10, null));
Check("Lieferung genehmigen", (await sup.ApproveAsync(dl2.Value!.Id, new ApprovalInput(null, null, null, null, null), "admin")).Ok);
Check("… Bestand 34 und Abrechnung 10 × 1,25 = 12,50",
    (await sArticles.ListAsync()).Single(a => a.Id == mate.Id).Stock == 34
    && (await sup.GetPayablesAsync(lea)).Any(p => p.Payable.Amount == 12.50m && p.Payable.Quantity == 10));

var water2 = (await sArticles.CreateAsync(new ArticleInput("Wasser", sCat, 1m, 0, 5), "admin")).Value!;
Check("Lieferant kann fremde Artikel nicht beliefern",
    !(await sup.SubmitAsync(lea, new SupplierRequestInput(SupplierRequestType.Delivery, water2.Id, null, null, null, null, 5, null))).Ok);
Check("Lieferant Max kann Leas Artikel nicht ändern",
    !(await sup.SubmitAsync(max, new SupplierRequestInput(SupplierRequestType.PriceChange, mate.Id, null, null, null, 0.5m, null, null))).Ok);
var wd = await sup.SubmitAsync(lea, new SupplierRequestInput(SupplierRequestType.Delivery, mate.Id, null, null, null, null, 3, null));
Check("Meldung zurückziehen", (await sup.WithdrawAsync(lea, wd.Value!.Id)).Ok);
Check("… fremde oder erledigte Meldung nicht zurückziehbar",
    !(await sup.WithdrawAsync(lea, wd.Value.Id)).Ok && !(await sup.WithdrawAsync(max, dl2.Value.Id)).Ok);
Check("… zurückgezogene Meldung kann nicht genehmigt werden",
    !(await sup.ApproveAsync(wd.Value.Id, new ApprovalInput(null, null, null, null, null), "admin")).Ok);
Check("Max sieht keine Abrechnung von Lea", (await sup.GetPayablesAsync(max)).Count == 0 && (await sup.GetRequestsAsync(max)).Count == 0);
Check("Offene Meldungen zählen (0)", await sup.CountPendingAsync() == 0);

var firstPay = (await sup.GetPayablesAsync(lea)).Single(p => p.Payable.Amount == 26.40m).Payable.Id;
var paidOne = await sup.MarkPaidAsync(firstPay, null, "bar", "admin");
Check("Einen Posten bezahlen (26,40)", paidOne.Ok && paidOne.Value == 26.40m);
var paidAll = await sup.MarkPaidAsync(null, lea, null, "admin");
Check("Alles bezahlen (12,50)", paidAll.Ok && paidAll.Value == 12.50m);
Check("… danach nichts mehr offen", !(await sup.MarkPaidAsync(null, lea, null, "admin")).Ok);
var leaSum = (await sup.GetSuppliersAsync()).Single(s => s.UserId == lea);
Check("Lieferanten-Übersicht: 1 Artikel, 0 offen, 38,90 bezahlt",
    leaSum.Articles == 1 && leaSum.OpenAmount == 0m && leaSum.PaidAmount == 38.90m);
SqliteConnection.ClearAllPools();
foreach (var f in new[] { supPath, supPath + "-wal", supPath + "-shm" })
    try { File.Delete(f); } catch { /* egal */ }

// =====================================================================
// Paket 5: Chargen (FIFO), Gebinde und Bewertungen (eigene Datenbank)
// =====================================================================
Console.WriteLine("\n--- Chargen und Bewertungen ---");
var fDir = Path.Combine(Path.GetTempPath(), $"kiosk-fifo-{Guid.NewGuid():N}");
Directory.CreateDirectory(fDir);
var fPath = Path.Combine(fDir, "kiosk.db");
var fFactory = new KioskDbContextFactory(DatabaseBootstrapper.BuildOptions(fPath));
await using (var db = fFactory.CreateDbContext()) await DatabaseBootstrapper.InitializeAsync(db, passwords);
var fArticles = new ArticleService(fFactory);
var fStock = new StockService(fFactory, options);
var fOrders = new OrderService(fFactory, options);
var fUsers = new UserService(fFactory, passwords);
var fRatings = new RatingService(fFactory);
var fCat = (await fArticles.GetCategoriesAsync())[0].Id;
async Task<int> BatchSum(int id) => (await fStock.GetBatchesAsync(id)).Sum(b => b.Remaining);
async Task<int> StockOf(int id) => (await fArticles.ListAsync()).Single(a => a.Id == id).Stock;

var cola = (await fArticles.CreateAsync(new ArticleInput("Cola", fCat, 1.50m, 0, 10, 0.80m), "admin")).Value!;
Check("Charge: Anfangsbestand wird erste Charge (10 × 0,80)",
    (await fStock.GetBatchesAsync(cola.Id)) is [{ Remaining: 10, UnitCost: 0.80m }]);
var rec = await fStock.BookAsync(cola.Id, MovementType.Wareneingang, 10, "Lieferung 2", "admin", 0.95m);
Check("Charge: Wareneingang mit neuem Preis 0,95", rec.Ok && (await fStock.GetBatchesAsync(cola.Id)).Count == 2);
Check("… Einkaufspreis des Artikels jetzt 0,95 (mit Historie)",
    (await fArticles.ListAsync()).Single(a => a.Id == cola.Id).PurchasePrice == 0.95m
    && (await fArticles.GetPurchaseHistoryAsync(cola.Id)).Count == 2);
var fifoBuyer = (await fUsers.CreateCustomerAsync("fifo", "Fifo", "admin")).Value!.User.Id;
var fo1 = (await fOrders.PlaceOrderAsync(fifoBuyer, new[] { new CartLine(cola.Id, 12) })).Value!;
Check("FIFO: 12 Stück = 10 × 0,80 + 2 × 0,95 → Ø 0,83 je Stück", fo1.Items[0].UnitCost == 0.83m);
Check("FIFO: alte Charge leer, neue hat noch 8",
    (await fStock.GetBatchesAsync(cola.Id)) is [{ Remaining: 8, UnitCost: 0.95m }]);
var fo2 = (await fOrders.PlaceOrderAsync(fifoBuyer, new[] { new CartLine(cola.Id, 3) })).Value!;
Check("FIFO: nächste Bestellung kostet 0,95 je Stück", fo2.Items[0].UnitCost == 0.95m);
Check("Storno legt die Ware als Charge zurück",
    (await fOrders.UpdateStatusAsync(fo2.Id, OrderStatus.Storniert, "admin")).Ok && await BatchSum(cola.Id) == 8);
await fStock.BookAsync(cola.Id, MovementType.Schwund, 1, "Bruch", "admin");
var lastMove = (await fStock.GetMovementsAsync(cola.Id)).First();
Check("Schwund wird mit dem Chargenpreis bewertet (0,95)", lastMove.UnitCost == 0.95m && lastMove.Quantity == -1);
Check("Chargen-Summe = Bestand (7)", await BatchSum(cola.Id) == 7 && await StockOf(cola.Id) == 7);

var pack = StockService.FromPacks(2, 20, 31.98m, "Kasten");
Check("Kasten: 2 × 20 für 31,98 € = 40 Stück à 0,80 €", pack.Ok && pack.Value.Quantity == 40 && pack.Value.UnitCost == 0.80m);
var riegel = StockService.FromPacks(1, 24, 9.60m, "Packung");
Check("Packung: 24 Riegel für 9,60 € = 0,40 € je Riegel", riegel.Ok && riegel.Value.UnitCost == 0.40m);
Check("Gebinde: ungültige Angaben abgelehnt",
    !StockService.FromPacks(0, 20, 10m, null).Ok && !StockService.FromPacks(1, 0, 10m, null).Ok && !StockService.FromPacks(1, 5, -1m, null).Ok);
var packBook = await fStock.BookAsync(cola.Id, MovementType.Wareneingang, pack.Value.Quantity, null, "admin", pack.Value.UnitCost, pack.Value.Note);
Check("Kasten einbuchen: Bestand 47, Charge mit Gebinde-Info",
    packBook.Ok && await StockOf(cola.Id) == 47 && (await fStock.GetBatchesAsync(cola.Id)).Any(b => b.Note!.Contains("Kasten") && b.Remaining == 40));
var kastenBatch = (await fStock.GetBatchesAsync(cola.Id)).First(b => b.Note!.Contains("Kasten"));
var corr = await fStock.CorrectBatchCostAsync(kastenBatch.Id, 0.85m, "admin");
Check("Charge korrigieren: 0,80 → 0,85", corr.Ok && corr.Value.AlreadySold == 0
    && (await fStock.GetBatchesAsync(cola.Id)).Single(b => b.Id == kastenBatch.Id).UnitCost == 0.85m);
Check("… neueste Charge: hinterlegter Einkaufspreis und Lagerbewegung mitkorrigiert",
    (await fArticles.ListAsync()).Single(a => a.Id == cola.Id).PurchasePrice == 0.85m
    && (await fStock.GetMovementsAsync(cola.Id)).First(m => m.Quantity == 40).UnitCost == 0.85m);
Check("Charge korrigieren: unverändert oder negativ abgelehnt",
    !(await fStock.CorrectBatchCostAsync(kastenBatch.Id, 0.85m, "admin")).Ok && !(await fStock.CorrectBatchCostAsync(kastenBatch.Id, -1m, "admin")).Ok);
Check("Negativer Einkaufspreis wird abgelehnt", !(await fStock.BookAsync(cola.Id, MovementType.Wareneingang, 1, null, "admin", -1m)).Ok);
var inv = await fStock.BookAsync(cola.Id, MovementType.Inventurkorrektur, -5, "Inventur", "admin");
Check("Inventur minus verbraucht Chargen (Summe = Bestand 42)", inv.Ok && await BatchSum(cola.Id) == 42 && await StockOf(cola.Id) == 42);

// Bewertungen
var rater = (await fUsers.CreateCustomerAsync("rita", "Rita", "admin")).Value!.User.Id;
Check("Bewertung: ohne Kauf nicht möglich", !(await fRatings.RateAsync(rater, cola.Id, 5, null)).Ok);
await fOrders.PlaceOrderAsync(rater, new[] { new CartLine(cola.Id, 1) });
Check("Bewertung: 6 Sterne abgelehnt", !(await fRatings.RateAsync(rater, cola.Id, 6, null)).Ok);
Check("Bewertung: zu langer Kommentar abgelehnt", !(await fRatings.RateAsync(rater, cola.Id, 4, new string('x', 301))).Ok);
Check("Bewertung nach Kauf: 4 Sterne mit Kommentar", (await fRatings.RateAsync(rater, cola.Id, 4, "  lecker  ")).Ok);
Check("Bewertung ändern statt doppelt", (await fRatings.RateAsync(rater, cola.Id, 5, null)).Ok
    && (await fRatings.GetForArticleAsync(cola.Id)) is [{ Stars: 5, Comment: null }]);
var sven = (await fUsers.CreateCustomerAsync("sven", "Sven", "admin")).Value!.User.Id;
var svenOrder = (await fOrders.PlaceOrderAsync(sven, new[] { new CartLine(cola.Id, 1) })).Value!;
await fOrders.UpdateStatusAsync(svenOrder.Id, OrderStatus.Storniert, "admin");
Check("Bewertung: stornierter Kauf zählt nicht", !(await fRatings.RateAsync(sven, cola.Id, 1, null)).Ok);
Check("Zweiter Käufer bewertet mit 1 Stern", (await fRatings.RateAsync(fifoBuyer, cola.Id, 1, "zu warm")).Ok);
var sum1 = (await fRatings.GetSummariesAsync())[cola.Id];
Check("Übersicht: Ø 3,0 aus 2 Bewertungen, zuletzt Fifo",
    sum1.Count == 2 && sum1.Average == 3.0 && sum1.Latest!.UserId == fifoBuyer && sum1.Latest.User?.Username == "fifo");
var rid = (await fRatings.GetForArticleAsync(cola.Id)).First(r => r.UserId == rater).Id;
Check("Admin löscht Bewertung", (await fRatings.DeleteAsync(rid, "admin")).Ok
    && (await fRatings.GetForArticleAsync(cola.Id)).All(r => r.UserId != rater));
Check("Eigene Bewertung löschen", (await fRatings.RateAsync(rater, cola.Id, 3, null)).Ok
    && (await fRatings.DeleteOwnAsync(rater, cola.Id)).Ok && !await fRatings.HasRatedAsync(rater));
// Wünsche
var fWishes = new WishService(fFactory);
var w1 = await fWishes.CreateAsync(rater, "Club Mate", "die normale");
Check("Wunsch eintragen", w1.Ok);
Check("… gleicher Wunsch (andere Schreibweise) wird abgelehnt", !(await fWishes.CreateAsync(fifoBuyer, "  club   MATE ", null)).Ok);
Check("… leerer oder zu langer Wunsch abgelehnt",
    !(await fWishes.CreateAsync(rater, " ", null)).Ok && !(await fWishes.CreateAsync(rater, new string('x', 81), null)).Ok);
Check("Eigenen Wunsch nicht liken", !(await fWishes.LikeAsync(rater, w1.Value!.Id, true)).Ok);
var lk = await fWishes.LikeAsync(fifoBuyer, w1.Value.Id, true);
Check("Fremden Wunsch liken (doppelt zählt einmal)", lk.Ok && (await fWishes.LikeAsync(fifoBuyer, w1.Value.Id, true)).Value == 1);
var w2 = await fWishes.CreateAsync(fifoBuyer, "Haribo", null);
var wl = await fWishes.ListAsync(fifoBuyer);
Check("Liste: meiste Likes zuerst, mit „von mir geliked“",
    wl[0].Wish.Id == w1.Value.Id && wl[0].Likes == 1 && wl[0].LikedByMe && wl[0].Wish.User?.Username == "rita" && !wl[1].LikedByMe);
Check("Like zurücknehmen", (await fWishes.LikeAsync(fifoBuyer, w1.Value.Id, false)).Value == 0);
for (var i = 0; i < 4; i++) await fWishes.CreateAsync(rater, $"Wunsch {i}", null);
Check("Höchstens 5 offene Wünsche je Person", !(await fWishes.CreateAsync(rater, "Wunsch 6", null)).Ok);
Check("Fremden Wunsch nicht löschen (ohne Admin)", !(await fWishes.DeleteAsync(rater, false, w2.Value!.Id, "rita")).Ok);
Check("Admin markiert als erfüllt; dann kein Like mehr",
    (await fWishes.SetDoneAsync(w1.Value.Id, true, "admin")).Ok && !(await fWishes.LikeAsync(fifoBuyer, w1.Value.Id, true)).Ok);
Check("Eigenen Wunsch löschen", (await fWishes.DeleteAsync(fifoBuyer, false, w2.Value.Id, "fifo")).Ok
    && (await fWishes.ListAsync(rater)).All(v => v.Wish.Id != w2.Value.Id));

// Social Hub
var comm = new CommunityService(fFactory, fOrders);
Check("Ausgeben: nicht an sich selbst, max. 10 Stück",
    !(await comm.GiveAsync(rater, rater, cola.Id, 1, null, false)).Ok && !(await comm.GiveAsync(fifoBuyer, rater, cola.Id, 11, null, false)).Ok);
var gift = await comm.GiveAsync(fifoBuyer, rater, cola.Id, 2, "Danke!", true);
Check("Fifo gibt Rita 2 Cola aus (zahlt selbst)", gift.Ok && gift.Value!.UserId == fifoBuyer && gift.Value.GiftToUserId == rater);
Check("… Rita bekommt Nachrichten (Geschenk + Wunsch erfüllt)",
    await comm.CountUnreadAsync(rater) == 2 && (await comm.GetNotificationsAsync(rater)).Any(n => n.Kind == "gift" && n.Text.Contains("Danke!"))
    && (await comm.GetNotificationsAsync(rater)).Any(n => n.Kind == "wish"));
Check("… öffentlich gewünscht: steht in den Neuigkeiten", (await comm.GetActivitiesAsync()).Any(a => a.Kind == "gift"));
await comm.MarkAllReadAsync(rater);
Check("Nachrichten als gelesen markieren", await comm.CountUnreadAsync(rater) == 0);
Check("Neuigkeiten: neuer Artikel und Bewertung erscheinen",
    (await comm.GetActivitiesAsync()).Any(a => a.Kind == "article" && a.Text.Contains("Cola"))
    && (await comm.GetActivitiesAsync()).Any(a => a.Kind == "rating"));

Check("Geburtstag: ungültige Angaben abgelehnt",
    !(await comm.SetProfileAsync(rater, 2, 31, false, null)).Ok && !(await comm.SetProfileAsync(rater, 5, null, false, null)).Ok);
Check("Geburtstag speichern (24.12.)", (await comm.SetProfileAsync(rater, 12, 24, false, cola.Id)).Ok);
Check("… wird am 24.12. angezeigt, sonst nicht",
    (await comm.BirthdaysTodayAsync(new DateTime(2026, 12, 24))).Any(b => b.UserId == rater)
    && !(await comm.BirthdaysTodayAsync(new DateTime(2026, 12, 23))).Any(b => b.UserId == rater));
await comm.SetProfileAsync(sven, 2, 29, false, null);
Check("29. Februar wird in Nicht-Schaltjahren am 28. gefeiert",
    (await comm.BirthdaysTodayAsync(new DateTime(2027, 2, 28))).Any(b => b.UserId == sven));

var goal = await comm.CreateGoalAsync("3 Getränke", "Eis für alle", 3, null, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(5), "admin");
Check("Gemeinschaftsziel anlegen", goal.Ok && !(await comm.CreateGoalAsync("x", "y", 0, null, DateTime.UtcNow, DateTime.UtcNow, "admin")).Ok);
var gp = (await comm.GetGoalsAsync()).Single(g => g.Goal.Id == goal.Value!.Id);
Check("… Fortschritt zählt verkaufte Stück und erkennt „erreicht“", gp.Progress >= 3 && gp.Goal.ReachedAt is not null);
Check("… alle bekommen eine Nachricht, einmalig",
    (await comm.GetNotificationsAsync(sven)).Count(n => n.Kind == "goal") == 1
    && (await comm.GetGoalsAsync()).Count >= 1 && (await comm.GetNotificationsAsync(sven)).Count(n => n.Kind == "goal") == 1);

Check("Umfrage: mindestens 2 Antworten", !(await comm.CreatePollAsync("Was?", new[] { "A", "a" }, "admin")).Ok);
var poll = await comm.CreatePollAsync("Welche Chips?", new[] { "Paprika", "Salz", "", "Sour Cream" }, "admin");
Check("Umfrage anlegen (leere Antworten ignoriert)", poll.Ok && poll.Value!.Options.Count == 3);
var optA = poll.Value!.Options[0].Id; var optB = poll.Value.Options[1].Id;
await comm.VoteAsync(rater, poll.Value.Id, optA);
await comm.VoteAsync(rater, poll.Value.Id, optB);
await comm.VoteAsync(fifoBuyer, poll.Value.Id, optB);
var pv = (await comm.GetPollsAsync(rater)).Single(p => p.Poll.Id == poll.Value.Id);
Check("Abstimmen und Stimme ändern: 2 Stimmen für Salz, meine = Salz", pv.Total == 2 && pv.Votes[optB] == 2 && pv.MyOptionId == optB);
await comm.SetPollClosedAsync(poll.Value.Id, true);
Check("Beendete Umfrage: keine Stimme mehr", !(await comm.VoteAsync(sven, poll.Value.Id, optA)).Ok);

var post = await comm.CreatePostAsync(rater, "Kuchen im Pausenraum 🍰");
Check("Pinnwand: Beitrag schreiben, zu lang abgelehnt", post.Ok && !(await comm.CreatePostAsync(rater, new string('x', 281))).Ok);
Check("Reaktion 👍 ja, unbekanntes Emoji nein",
    (await comm.ReactAsync(fifoBuyer, post.Value!.Id, "👍", true)).Ok && !(await comm.ReactAsync(fifoBuyer, post.Value.Id, "💩", true)).Ok);
var postView = (await comm.GetPostsAsync(fifoBuyer)).Single(p => p.Post.Id == post.Value.Id);
Check("… Zählung und „meine Reaktion“", postView.Reactions["👍"] == 1 && postView.Mine.Contains("👍"));
await comm.CreatePostAsync(rater, "zwei"); await comm.CreatePostAsync(rater, "drei");
Check("Pinnwand: nicht mehr als 3 Beiträge pro Minute", !(await comm.CreatePostAsync(rater, "vier")).Ok);
Check("Fremden Beitrag nur als Admin löschen",
    !(await comm.DeletePostAsync(fifoBuyer, false, post.Value.Id, "fifo")).Ok && (await comm.DeletePostAsync(fifoBuyer, true, post.Value.Id, "admin")).Ok);

Check("Pong: unmögliche Ergebnisse abgelehnt",
    !(await comm.AddPongResultAsync(sven, 8, 0)).Ok && !(await comm.AddPongResultAsync(sven, 5, 3)).Ok && !(await comm.AddPongResultAsync(sven, 7, 7)).Ok);
Check("Pong: 7:0 eintragen, gleich danach nochmal nicht",
    (await comm.AddPongResultAsync(sven, 7, 0)).Ok && !(await comm.AddPongResultAsync(sven, 7, 1)).Ok);
var lb = await comm.PongLeaderboardAsync();
Check("Pong-Bestenliste und Neuigkeit zum 7:0",
    lb.Any(e => e.UserId == sven && e.Wins == 1 && e.BestMargin == 7) && (await comm.GetActivitiesAsync()).Any(a => a.Kind == "pong"));

var bFifo = await comm.BadgesAsync(fifoBuyer);
var bSven = await comm.BadgesAsync(sven);
Check("Abzeichen: Spendierfreudig, Pong-Legende", bFifo.Any(b => b.Key == "giver") && bSven.Any(b => b.Key == "pong70"));
Check("Profil privat: andere sehen keine Abzeichen und kein Lieblingsprodukt",
    (await comm.GetProfileAsync(rater, false))!.Badges.Count == 0 && (await comm.GetProfileAsync(rater, false))!.FavoriteArticle is null
    && (await comm.GetProfileAsync(rater, true))!.FavoriteArticle == "Cola");
await comm.SetProfileAsync(rater, 12, 24, true, cola.Id);
Check("Profil öffentlich: Abzeichen sichtbar", (await comm.GetProfileAsync(rater, false))!.Badges.Count > 0);
var nobody = (await fUsers.CreateCustomerAsync("nobody", "Niemand", "admin")).Value!.User.Id;
Check("Profilbild nur bei öffentlicher Spur sichtbar", !await comm.IsVisibleAsync(nobody) && await comm.IsVisibleAsync(sven));

// Tägliche Sicherung
var bDir = DailyBackup.BackupFolder(fPath);
Directory.CreateDirectory(bDir);
File.WriteAllText(Path.Combine(bDir, "taeglich-20200101.db"), "alt");
File.WriteAllText(Path.Combine(bDir, "vor-update-v4-20200101-120000.db"), "update");
var today = new DateTime(2026, 12, 2);
var made = await DailyBackup.RunAsync(fPath, today);
Check("Tägliche Sicherung angelegt", made is not null && File.Exists(made) && new FileInfo(made).Length > 0);
Check("… pro Tag nur eine Sicherung", await DailyBackup.RunAsync(fPath, today) is null);
Check("… älter als 14 Tage gelöscht, Update-Sicherungen bleiben",
    !File.Exists(Path.Combine(bDir, "taeglich-20200101.db")) && File.Exists(Path.Combine(bDir, "vor-update-v4-20200101-120000.db")));
await DailyBackup.RunAsync(fPath, today.AddDays(13));
Check("… 14 Tage später ist die erste noch da", File.Exists(made!));
await DailyBackup.RunAsync(fPath, today.AddDays(14));
Check("… danach wird sie gelöscht", !File.Exists(made!));
await using (var bcon = new SqliteConnection($"Data Source={Path.Combine(bDir, "taeglich-20261216.db")};Pooling=False"))
{
    await bcon.OpenAsync();
    await using var bcmd = bcon.CreateCommand();
    bcmd.CommandText = "SELECT COUNT(*) FROM Articles";
    Check("Sicherung ist eine lesbare Datenbank", Convert.ToInt32(await bcmd.ExecuteScalarAsync()) >= 1);
}
SqliteConnection.ClearAllPools();
try { Directory.Delete(fDir, true); } catch { /* egal */ }

// =====================================================================
// Paket 1: Rechte und Upload über echte HTTP-Aufrufe
// =====================================================================
Console.WriteLine("\n--- Rechte und Upload (HTTP) ---");
var webDataDir = Path.Combine(Path.GetTempPath(), $"kiosk-web-{Guid.NewGuid():N}");
var avatarDir = Path.Combine(webDataDir, "avatars");
await using (var host = new KioskWebHost(articles, orders, users, stock, new AuditService(factory), new AvatarStore(avatarDir), new DebtService(factory),
    new ReportService(factory), new FavoriteService(factory), new SupplierService(factory, articles, stock), new RatingService(factory), new WishService(factory),
    new CommunityService(factory, orders), new TabletService(factory, passwords)))
{
    var started = await host.StartAsync(new ServerSettings { Port = 5199, LanAccess = false });
    Check("Testserver startet auf Port 5199" + (started.Ok ? "" : $" ({started.Error})"), started.Ok);
    if (started.Ok)
    {
        var customerPw = (await users.ResetPasswordAsync(userId, "test")).Value!;
        await users.ChangePasswordAsync(userId, customerPw, "Kunde-Test-123");
        var adminUser = (await users.ListAsync(UserRole.Admin)).First();
        var adminPw = (await users.ResetPasswordAsync(adminUser.Id, "test")).Value!;
        await users.ChangePasswordAsync(adminUser.Id, adminPw, "Admin-Test-123");

        static HttpClient Client(bool kioskHeader = true)
        {
            var c = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() })
            { BaseAddress = new Uri("http://localhost:5199") };
            if (kioskHeader) c.DefaultRequestHeaders.Add("X-Kiosk", "1");
            return c;
        }
        static async Task<HttpResponseMessage> Upload(HttpClient c, byte[] bytes, string name, string type)
        {
            using var form = new MultipartFormDataContent();
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue(type);
            form.Add(part, "file", name);
            return await c.PostAsync("/api/avatar", form);
        }

        using var guest = Client();
        Check("Rechte: ohne Login keine Admin-API (401)", (await guest.GetAsync("/api/admin/articles")).StatusCode == HttpStatusCode.Unauthorized);
        Check("Rechte: ohne Login kein Profilbild (401)", (await guest.GetAsync("/api/avatar")).StatusCode == HttpStatusCode.Unauthorized);

        using var noHeader = Client(kioskHeader: false);
        Check("CSRF-Schutz: Schreibzugriff ohne Kiosk-Header abgelehnt",
            (await noHeader.PostAsJsonAsync("/api/login", new { username = "anna", password = "Kunde-Test-123" })).StatusCode == HttpStatusCode.BadRequest);

        using var customer = Client();
        Check("Login Kunde über HTTP",
            (await customer.PostAsJsonAsync("/api/login", new { username = "anna", password = "Kunde-Test-123" })).IsSuccessStatusCode);
        Check("Rechte: Kunde bekommt 403 auf Admin-API", (await customer.GetAsync("/api/admin/customers")).StatusCode == HttpStatusCode.Forbidden);
        Check("Rechte: Kunde darf Shop-Artikel lesen", (await customer.GetAsync("/api/articles")).IsSuccessStatusCode);

        var themeRes = await customer.PostAsJsonAsync("/api/settings/theme", new { theme = "light" });
        var me = await customer.GetFromJsonAsync<JsonElement>("/api/me");
        Check("Darstellung über API gespeichert und beim Login geliefert",
            themeRes.IsSuccessStatusCode && me.GetProperty("theme").GetString() == "light");

        Check("Upload: gefälschtes Bild wird abgelehnt (400)",
            (await Upload(customer, Encoding.UTF8.GetBytes("<html><script>x</script></html>"), "x.png", "image/png")).StatusCode == HttpStatusCode.BadRequest);
        var up = await Upload(customer, MakeImage(800, 600, SKEncodedImageFormat.Jpeg), "foto.jpg", "image/jpeg");
        Check("Upload: echtes Bild wird gespeichert", up.IsSuccessStatusCode);
        Check("Upload: eigenes Profilbild abrufbar (256×256)", Dim(await customer.GetByteArrayAsync("/api/avatar")) == (256, 256));
        Check("Upload: genau eine Datei im privaten Ordner", Directory.GetFiles(avatarDir).Length == 1);
        var up2 = await Upload(customer, MakeImage(400, 400), "neu.png", "image/png");
        Check("Upload: Ersetzen löscht das alte Bild", up2.IsSuccessStatusCode && Directory.GetFiles(avatarDir).Length == 1);
        var del = await customer.DeleteAsync("/api/avatar");
        Check("Upload: Bild entfernen",
            del.IsSuccessStatusCode && Directory.GetFiles(avatarDir).Length == 0
            && (await customer.GetAsync("/api/avatar")).StatusCode == HttpStatusCode.NotFound);

        using var admin = Client();
        await admin.PostAsJsonAsync("/api/login", new { username = "admin", password = "Admin-Test-123" });
        Check("Rechte: Admin darf Admin-API nutzen", (await admin.GetAsync("/api/admin/customers")).IsSuccessStatusCode);


        // ---------- Schulden über HTTP: jeder sieht nur sich selbst ----------
        var benPw = (await users.ResetPasswordAsync(benId, "test")).Value!;
        await users.ChangePasswordAsync(benId, benPw, "Ben-Test-12345");
        using var benClient = Client();
        await benClient.PostAsJsonAsync("/api/login", new { username = "ben", password = "Ben-Test-12345" });
        var benDebts = await benClient.GetFromJsonAsync<JsonElement>("/api/debts/me");
        Check("Offene Zahlungen (HTTP): Ben sieht seinen Stand 2,50",
            benDebts.GetProperty("username").GetString() == "ben" && benDebts.GetProperty("balance").GetDecimal() == 2.5m);
        var annaDebts = await customer.GetFromJsonAsync<JsonElement>("/api/debts/me");
        Check("Offene Zahlungen (HTTP): Anna sieht nur ihr eigenes Konto",
            annaDebts.GetProperty("username").GetString() == "anna"
            && annaDebts.GetProperty("items").EnumerateArray().All(i => !i.GetProperty("description").GetString()!.Contains("Wasser")));
        Check("Rechte: Kunde bekommt 403 auf Übersicht offene Zahlungen", (await customer.GetAsync("/api/admin/debts")).StatusCode == HttpStatusCode.Forbidden);
        Check("Rechte: Kunde kann keine Zahlung buchen",
            (await benClient.PostAsJsonAsync($"/api/admin/debts/{benId}/payments", new { amount = 100, method = 0 })).StatusCode == HttpStatusCode.Forbidden);
        Check("Offene Zahlungen (HTTP): Admin sieht Übersicht", (await admin.GetAsync("/api/admin/debts")).IsSuccessStatusCode);
        var csv = await admin.GetAsync("/api/admin/export/debts.csv");
        var csvText = await csv.Content.ReadAsStringAsync();
        Check("Export: CSV für Excel mit Ben", csv.IsSuccessStatusCode
            && csv.Content.Headers.ContentType?.MediaType == "text/csv" && csvText.Contains("ben;Ben;2,50"));
        Check("Gutschrift ohne Begründung über HTTP abgelehnt (400)",
            (await admin.PostAsJsonAsync($"/api/admin/debts/{benId}/payments", new { amount = 1, method = 5 })).StatusCode == HttpStatusCode.BadRequest);

        var entryBody = new { lines = new[] { new { articleId = water.Id, quantity = 1 } } };
        Check("Rechte: Kunde kann keine offenen Beträge eintragen",
            (await benClient.PostAsJsonAsync($"/api/admin/debts/{benId}/orders", entryBody)).StatusCode == HttpStatusCode.Forbidden);
        var entryRes = await admin.PostAsJsonAsync($"/api/admin/debts/{benId}/orders", entryBody);
        var benAfter = await benClient.GetFromJsonAsync<JsonElement>("/api/debts/me");
        Check("Admin trägt über HTTP Artikel ein, Ben sieht 4,50 offen",
            entryRes.IsSuccessStatusCode && benAfter.GetProperty("balance").GetDecimal() == 4.5m);
        var payAll = await admin.PostAsJsonAsync($"/api/admin/debts/{benId}/pay-all", new { amount = 0, method = 0 });
        var benPaid = await benClient.GetFromJsonAsync<JsonElement>("/api/debts/me");
        Check("Alles bezahlt über HTTP", payAll.IsSuccessStatusCode && benPaid.GetProperty("balance").GetDecimal() == 0m);

        // ---------- Paket 3 über HTTP ----------
        Check("Rechte: Kunde bekommt 403 auf die Gewinnauswertung",
            (await customer.GetAsync("/api/admin/reports/profit")).StatusCode == HttpStatusCode.Forbidden);
        var profit = await admin.GetAsync("/api/admin/reports/profit");
        var profitJson = await profit.Content.ReadFromJsonAsync<JsonElement>();
        Check("Gewinnauswertung (HTTP) für Admin", profit.IsSuccessStatusCode && profitJson.TryGetProperty("grossProfit", out _));
        var profitCsv = await admin.GetAsync("/api/admin/export/profit.csv");
        Check("Export Gewinnauswertung als CSV", profitCsv.IsSuccessStatusCode
            && (await profitCsv.Content.ReadAsStringAsync()).Contains("Rohgewinn"));
        Check("Favorit über HTTP setzen",
            (await customer.PutAsJsonAsync($"/api/favorites/{water.Id}", new { favorite = true })).IsSuccessStatusCode);
        var annaFavs = await customer.GetFromJsonAsync<int[]>("/api/favorites");
        var benFavs = await benClient.GetFromJsonAsync<int[]>("/api/favorites");
        Check("Favoriten (HTTP) nur beim eigenen Konto", annaFavs!.Contains(water.Id) && !benFavs!.Contains(water.Id));
        Check("Bestseller (HTTP) abrufbar", (await customer.GetAsync("/api/articles/bestsellers")).IsSuccessStatusCode);
        var adminArticles = await admin.GetFromJsonAsync<JsonElement>("/api/admin/articles");
        Check("Einkaufspreis nur in der Admin-Liste", adminArticles.EnumerateArray().All(a => a.TryGetProperty("purchasePrice", out _))
            && (await customer.GetFromJsonAsync<JsonElement>("/api/articles")).EnumerateArray().All(a => !a.TryGetProperty("purchasePrice", out _)));

        // ---------- Paket 4 über HTTP ----------
        var ver = await guest.GetFromJsonAsync<JsonElement>("/api/version");
        var verText = ver.GetProperty("version").GetString();
        Check($"Version ohne Login abrufbar ({verText})", !string.IsNullOrWhiteSpace(verText) && !verText.Contains('+'));
        var startPage = await guest.GetAsync("/");
        var startHtml = await startPage.Content.ReadAsStringAsync();
        Check("Startseite: Skripte mit Versionsnummer, nicht zwischengespeichert",
            startPage.IsSuccessStatusCode && startHtml.Contains($"app.js?v={Uri.EscapeDataString(verText!)}")
            && startHtml.Contains("app.css?v=") && startPage.Headers.CacheControl?.NoStore == true);
        var appJs = await guest.GetAsync("/app.js?v=x");
        Check("Skripte: Browser fragt nach Update immer nach (no-cache)",
            appJs.IsSuccessStatusCode && appJs.Headers.CacheControl?.NoCache == true);
        var meAdmin = await admin.GetFromJsonAsync<JsonElement>("/api/me");
        Check("Profil: Admin ist Inhaber", meAdmin.GetProperty("isOwner").GetBoolean());
        Check("Rechte: Kunde ohne Freischaltung bekommt 403 im Lieferanten-Bereich",
            (await customer.GetAsync("/api/supplier/overview")).StatusCode == HttpStatusCode.Forbidden);
        Check("Rechte: Kunde kann sich nicht selbst zum Lieferanten machen",
            (await customer.PostAsJsonAsync($"/api/admin/customers/{userId}/supplier", new { value = true })).StatusCode == HttpStatusCode.Forbidden);
        Check("Admin schaltet Anna als Lieferantin frei",
            (await admin.PostAsJsonAsync($"/api/admin/customers/{userId}/supplier", new { value = true })).IsSuccessStatusCode);
        Check("Lieferantin sieht ihren Bereich", (await customer.GetAsync("/api/supplier/overview")).IsSuccessStatusCode);
        var offer = await customer.PostAsJsonAsync("/api/supplier/requests",
            new { type = 0, name = "Club Mate", categoryId = cats[0].Id, suggestedPrice = 2.5m, purchasePrice = 1.2m, quantity = 5 });
        var offerId = (await offer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Check("Lieferantin bietet Artikel über HTTP an", offer.IsSuccessStatusCode);
        Check("Rechte: Lieferantin kann nicht selbst genehmigen",
            (await customer.PostAsJsonAsync($"/api/admin/suppliers/requests/{offerId}/approve", new { })).StatusCode == HttpStatusCode.Forbidden);
        Check("… Artikel noch nicht im Shop",
            (await customer.GetFromJsonAsync<JsonElement>("/api/articles")).EnumerateArray().All(a => a.GetProperty("name").GetString() != "Club Mate"));
        var pendingList = await admin.GetFromJsonAsync<JsonElement>("/api/admin/suppliers/requests?pending=true");
        Check("Admin sieht die offene Meldung", pendingList.EnumerateArray().Any(r => r.GetProperty("id").GetInt32() == offerId
            && r.GetProperty("type").GetString() == "NewArticle"));
        Check("Admin genehmigt über HTTP",
            (await admin.PostAsJsonAsync($"/api/admin/suppliers/requests/{offerId}/approve", new { })).IsSuccessStatusCode);
        var annaSup = await customer.GetFromJsonAsync<JsonElement>("/api/supplier/overview");
        Check("Lieferantin sieht Artikel und 6,00 offen",
            annaSup.GetProperty("articles").GetArrayLength() == 1 && annaSup.GetProperty("openAmount").GetDecimal() == 6.00m);
        Check("Artikel ist jetzt im Shop",
            (await customer.GetFromJsonAsync<JsonElement>("/api/articles")).EnumerateArray().Any(a => a.GetProperty("name").GetString() == "Club Mate"));

        var carlNew = (await users.CreateCustomerAsync("carl", "Carl", "admin")).Value!;
        await users.ChangePasswordAsync(carlNew.User.Id, carlNew.InitialPassword, "Carl-Test-12345");
        using var carl = Client();
        await carl.PostAsJsonAsync("/api/login", new { username = "carl", password = "Carl-Test-12345" });
        Check("Rechte: Kunde Carl bekommt 403 auf Admin-API", (await carl.GetAsync("/api/admin/customers")).StatusCode == HttpStatusCode.Forbidden);
        Check("Inhaber macht Carl zum Admin",
            (await admin.PostAsJsonAsync($"/api/admin/customers/{carlNew.User.Id}/admin", new { value = true })).IsSuccessStatusCode);
        Check("… alte Anmeldung von Carl wird ungültig (neu anmelden)", (await carl.GetAsync("/api/me")).StatusCode == HttpStatusCode.Unauthorized);
        await carl.PostAsJsonAsync("/api/login", new { username = "carl", password = "Carl-Test-12345" });
        Check("… nach neuer Anmeldung darf Carl die Admin-API nutzen", (await carl.GetAsync("/api/admin/customers")).IsSuccessStatusCode);
        Check("Rechte: Admin Carl kann dem Inhaber nichts entziehen",
            (await carl.PostAsJsonAsync($"/api/admin/customers/{adminUser.Id}/admin", new { value = false })).StatusCode == HttpStatusCode.Forbidden);
        Check("Rechte: Admin Carl kann den Inhaber nicht sperren",
            !(await carl.PostAsJsonAsync($"/api/admin/customers/{adminUser.Id}/lock", new { locked = true })).IsSuccessStatusCode
            && !(await users.GetAsync(adminUser.Id))!.IsLocked);
        Check("Inhaber entzieht Carl die Admin-Rechte",
            (await admin.PostAsJsonAsync($"/api/admin/customers/{carlNew.User.Id}/admin", new { value = false })).IsSuccessStatusCode);
        Check("… Carl verliert sofort den Admin-Zugang", !(await carl.GetAsync("/api/admin/customers")).IsSuccessStatusCode);

        // ---------- Paket 5 über HTTP: Bewertungen, Profilbild-Freigabe, Gebinde, Datenschutz ----------
        var clubMate = (await customer.GetFromJsonAsync<JsonElement>("/api/articles")).EnumerateArray()
            .First(a => a.GetProperty("name").GetString() == "Club Mate").GetProperty("id").GetInt32();
        Check("Bewertung über HTTP ohne Kauf abgelehnt",
            (await customer.PostAsJsonAsync($"/api/articles/{clubMate}/rating", new { stars = 5 })).StatusCode == HttpStatusCode.BadRequest);
        var buy = await customer.PostAsJsonAsync("/api/orders", new { lines = new[] { new { articleId = clubMate, quantity = 1 } } });
        Check("Anna kauft Club Mate", buy.IsSuccessStatusCode);
        var mine = await customer.GetFromJsonAsync<JsonElement>("/api/ratings/mine");
        Check("… Club Mate ist jetzt bewertbar", mine.GetProperty("ratable").EnumerateArray().Any(x => x.GetInt32() == clubMate));
        await Upload(customer, MakeImage(300, 300, SKEncodedImageFormat.Png), "ich.png", "image/png");
        var doraNew = (await users.CreateCustomerAsync("dora", "Dora", "admin")).Value!;
        await users.ChangePasswordAsync(doraNew.User.Id, doraNew.InitialPassword, "Dora-Test-12345");
        using var dora = Client();
        await dora.PostAsJsonAsync("/api/login", new { username = "dora", password = "Dora-Test-12345" });
        Check("Profilbild: ohne Bewertung für andere nicht sichtbar",
            (await dora.GetAsync($"/api/users/{userId}/avatar")).StatusCode == HttpStatusCode.NotFound);
        Check("Anna bewertet Club Mate mit 4 Sternen",
            (await customer.PostAsJsonAsync($"/api/articles/{clubMate}/rating", new { stars = 4, comment = "Gut gekühlt" })).IsSuccessStatusCode);
        Check("Profilbild: nach Bewertung für andere sichtbar", (await dora.GetAsync($"/api/users/{userId}/avatar")).IsSuccessStatusCode);
        var shopCm = (await dora.GetFromJsonAsync<JsonElement>("/api/articles")).EnumerateArray()
            .First(a => a.GetProperty("id").GetInt32() == clubMate);
        Check("Shop zeigt Ø 4,0, 1 Bewertung, zuletzt Anna mit Bild",
            shopCm.GetProperty("ratingAvg").GetDouble() == 4.0 && shopCm.GetProperty("ratingCount").GetInt32() == 1
            && shopCm.GetProperty("lastRater").GetProperty("userId").GetInt32() == userId
            && shopCm.GetProperty("lastRater").GetProperty("avatarVersion").ValueKind == JsonValueKind.String);
        var detail = await dora.GetFromJsonAsync<JsonElement>($"/api/articles/{clubMate}/ratings");
        Check("Bewertungsliste mit Kommentar; Dora darf (noch) nicht bewerten",
            detail.GetProperty("ratings")[0].GetProperty("comment").GetString() == "Gut gekühlt" && !detail.GetProperty("canRate").GetBoolean());
        var ratingId = detail.GetProperty("ratings")[0].GetProperty("id").GetInt32();
        Check("Rechte: Kunde kann fremde Bewertung nicht löschen",
            (await dora.PostAsync($"/api/admin/ratings/{ratingId}/delete", null)).StatusCode == HttpStatusCode.Forbidden);

        var packRes = await admin.PostAsJsonAsync("/api/admin/stock",
            new { articleId = clubMate, type = 0, quantity = 0, packs = 2, perPack = 20, packTotal = 31.98m, packName = "Kasten" });
        var packJson = await packRes.Content.ReadFromJsonAsync<JsonElement>();
        Check("Kasten über HTTP einbuchen: 40 Stück à 0,80",
            packRes.IsSuccessStatusCode && packJson.GetProperty("quantity").GetInt32() == 40 && packJson.GetProperty("unitCost").GetDecimal() == 0.80m);
        var batches = await admin.GetFromJsonAsync<JsonElement>($"/api/admin/articles/{clubMate}/batches");
        Check("Chargen-Liste zeigt die Kasten-Charge", batches.EnumerateArray().Any(b => b.GetProperty("remaining").GetInt32() == 40
            && b.GetProperty("unitCost").GetDecimal() == 0.80m));
        Check("Rechte: Kunde sieht keine Chargen",
            (await customer.GetAsync($"/api/admin/articles/{clubMate}/batches")).StatusCode == HttpStatusCode.Forbidden);

        var wishRes = await customer.PostAsJsonAsync("/api/wishes", new { name = "Mate Eistee", note = "Pfirsich" });
        var wishId = (await wishRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Check("Wunsch über HTTP eintragen", wishRes.IsSuccessStatusCode);
        Check("Eigenen Wunsch über HTTP nicht liken",
            (await customer.PostAsJsonAsync($"/api/wishes/{wishId}/like", new { value = true })).StatusCode == HttpStatusCode.BadRequest);
        var likeRes = await dora.PostAsJsonAsync($"/api/wishes/{wishId}/like", new { value = true });
        Check("Dora liked den Wunsch", likeRes.IsSuccessStatusCode
            && (await likeRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("likes").GetInt32() == 1);
        var wl2 = (await dora.GetFromJsonAsync<JsonElement>("/api/wishes")).EnumerateArray().First(w => w.GetProperty("id").GetInt32() == wishId);
        Check("Wunschliste zeigt Profil, Likes und „von mir geliked“",
            wl2.GetProperty("userId").GetInt32() == userId && wl2.GetProperty("likes").GetInt32() == 1
            && wl2.GetProperty("likedByMe").GetBoolean() && !wl2.GetProperty("isMine").GetBoolean());
        Check("Rechte: Dora kann Annas Wunsch nicht löschen",
            (await dora.PostAsync($"/api/wishes/{wishId}/delete", null)).StatusCode == HttpStatusCode.Forbidden);
        Check("Rechte: Kunde kann nicht als erfüllt markieren",
            (await dora.PostAsJsonAsync($"/api/admin/wishes/{wishId}/done", new { value = true })).StatusCode == HttpStatusCode.Forbidden);
        Check("Admin markiert Wunsch als erfüllt",
            (await admin.PostAsJsonAsync($"/api/admin/wishes/{wishId}/done", new { value = true })).IsSuccessStatusCode);

        // ---------- Paket 6 über HTTP: Social Hub ----------
        Check("Social Hub abrufbar", (await dora.GetAsync("/api/community")).IsSuccessStatusCode);
        var giftRes = await customer.PostAsJsonAsync("/api/gifts",
            new { toUserId = doraNew.User.Id, articleId = clubMate, quantity = 1, message = "Für dich!", showPublic = false });
        Check("Anna gibt Dora ein Club Mate aus", giftRes.IsSuccessStatusCode);
        Check("… Dora hat eine neue Nachricht",
            (await dora.GetFromJsonAsync<JsonElement>("/api/notifications/count")).GetProperty("unread").GetInt32() >= 1);
        Check("… in Annas Bestellungen steht „an Dora“",
            (await customer.GetFromJsonAsync<JsonElement>("/api/orders")).EnumerateArray()
                .Any(o => o.TryGetProperty("giftTo", out var gt) && gt.GetString() == "Dora"));
        Check("… nicht öffentlich: keine Neuigkeit",
            !(await dora.GetFromJsonAsync<JsonElement>("/api/community")).GetProperty("activities").EnumerateArray()
                .Any(a => a.GetProperty("kind").GetString() == "gift"));
        Check("Rechte: Kunde kann keine Umfrage anlegen",
            (await dora.PostAsJsonAsync("/api/admin/community/polls", new { question = "Hallo?", options = new[] { "a", "b" } })).StatusCode == HttpStatusCode.Forbidden);
        var pollRes = await admin.PostAsJsonAsync("/api/admin/community/polls", new { question = "Eis oder Kuchen?", options = new[] { "Eis", "Kuchen" } });
        var pollId = (await pollRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var pollList = await dora.GetFromJsonAsync<JsonElement>("/api/polls");
        var kuchen = pollList.EnumerateArray().First(p => p.GetProperty("id").GetInt32() == pollId).GetProperty("options")[1].GetProperty("id").GetInt32();
        Check("Dora stimmt ab", (await dora.PostAsJsonAsync($"/api/polls/{pollId}/vote", new { optionId = kuchen })).IsSuccessStatusCode);
        var pollAfter = (await customer.GetFromJsonAsync<JsonElement>("/api/polls")).EnumerateArray().First(p => p.GetProperty("id").GetInt32() == pollId);
        Check("… Anna sieht 1 Stimme, aber nicht wer", pollAfter.GetProperty("total").GetInt32() == 1
            && pollAfter.GetProperty("myOptionId").ValueKind == JsonValueKind.Null);
        var postRes = await dora.PostAsJsonAsync("/api/posts", new { text = "Wer will mit zum Bäcker?" });
        var postId = (await postRes.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        Check("Pinnwand über HTTP", postRes.IsSuccessStatusCode
            && (await customer.PostAsJsonAsync($"/api/posts/{postId}/react", new { emoji = "🎉", value = true })).IsSuccessStatusCode);
        Check("Rechte: Anna kann Doras Beitrag nicht löschen",
            (await customer.PostAsync($"/api/posts/{postId}/delete", null)).StatusCode == HttpStatusCode.Forbidden);
        var doraProfile = await customer.GetFromJsonAsync<JsonElement>($"/api/users/{doraNew.User.Id}/profile");
        Check("Profil von Dora: privat, keine Einstellungen sichtbar",
            !doraProfile.GetProperty("isPublic").GetBoolean() && doraProfile.GetProperty("settings").ValueKind == JsonValueKind.Null);
        Check("Pong-Ergebnis über HTTP", (await dora.PostAsJsonAsync("/api/pong/results", new { points = 7, cpuPoints = 4 })).IsSuccessStatusCode
            && (await dora.GetFromJsonAsync<JsonElement>("/api/pong/leaderboard")).GetArrayLength() >= 1);

        // ---------- Schalter für Social-Funktionen ----------
        Check("Rechte: Kunde kann Social-Funktionen nicht schalten",
            (await customer.PostAsJsonAsync("/api/admin/features", new { board = false })).StatusCode == HttpStatusCode.Forbidden);
        var featOff = await admin.PostAsJsonAsync("/api/admin/features",
            new { ratings = false, wishes = true, gifts = false, birthdays = true, goals = true, polls = true, board = false, pongBoard = false, news = true, profiles = false });
        Check("Admin schaltet Pinnwand, Pong-Bestenliste, Ausgeben, Bewertungen und Profile aus", featOff.IsSuccessStatusCode
            && !(await dora.GetFromJsonAsync<JsonElement>("/api/features")).GetProperty("board").GetBoolean());
        Check("… Pinnwand, Pong-Bestenliste und Ausgeben sind gesperrt",
            (await dora.GetAsync("/api/posts")).StatusCode == HttpStatusCode.Forbidden
            && (await dora.PostAsJsonAsync("/api/pong/results", new { points = 7, cpuPoints = 1 })).StatusCode == HttpStatusCode.Forbidden
            && (await customer.PostAsJsonAsync("/api/gifts", new { toUserId = doraNew.User.Id, articleId = clubMate, quantity = 1 })).StatusCode == HttpStatusCode.Forbidden);
        Check("… Bewertungen ausgeblendet und gesperrt",
            (await dora.GetFromJsonAsync<JsonElement>("/api/articles")).EnumerateArray().All(a => a.GetProperty("ratingCount").GetInt32() == 0)
            && (await dora.GetAsync($"/api/articles/{clubMate}/ratings")).StatusCode == HttpStatusCode.Forbidden);
        Check("… fremde Profile gesperrt, eigenes geht (Einstellungen)",
            (await customer.GetAsync($"/api/users/{doraNew.User.Id}/profile")).StatusCode == HttpStatusCode.Forbidden
            && (await dora.GetAsync($"/api/users/{doraNew.User.Id}/profile")).IsSuccessStatusCode);
        Check("… Umfragen bleiben an", (await dora.GetAsync("/api/polls")).IsSuccessStatusCode);
        Check("Alles wieder einschalten", (await admin.PostAsJsonAsync("/api/admin/features", new { ratings = true, wishes = true, gifts = true, birthdays = true, goals = true, polls = true, board = true, pongBoard = true, news = true, profiles = true })).IsSuccessStatusCode
            && (await dora.GetAsync("/api/posts")).IsSuccessStatusCode);

        // ---------- Anzeigename selbst ändern ----------
        Check("Anzeigename ändern", (await customer.PostAsJsonAsync("/api/settings/display-name", new { displayName = "  Anni  Banani " })).IsSuccessStatusCode
            && (await customer.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("displayName").GetString() == "Anni Banani");
        Check("… nicht den Namen anderer übernehmen",
            (await customer.PostAsJsonAsync("/api/settings/display-name", new { displayName = "dora" })).StatusCode == HttpStatusCode.BadRequest
            && (await customer.PostAsJsonAsync("/api/settings/display-name", new { displayName = "ADMIN" })).StatusCode == HttpStatusCode.BadRequest);
        Check("… zu kurz/zu lang abgelehnt",
            (await customer.PostAsJsonAsync("/api/settings/display-name", new { displayName = "A" })).StatusCode == HttpStatusCode.BadRequest
            && (await customer.PostAsJsonAsync("/api/settings/display-name", new { displayName = new string('x', 41) })).StatusCode == HttpStatusCode.BadRequest);
        var adminOrders = await admin.GetFromJsonAsync<JsonElement>("/api/admin/orders");
        Check("… Bestellungen beim Admin behalten den Benutzernamen",
            adminOrders.EnumerateArray().Any(o => o.GetProperty("username").GetString() == "anna" && o.GetProperty("customer").GetString() == "Anni Banani"));

        // ---------- App (PWA) und Kiosk-Tablet ----------
        var tabletPage = await guest.GetAsync("/tablet");
        Check("Tablet-Seite mit Versionsnummer, App-Manifest und Service Worker erreichbar",
            tabletPage.IsSuccessStatusCode && (await tabletPage.Content.ReadAsStringAsync()).Contains("tablet.js?v=")
            && (await guest.GetAsync("/manifest.webmanifest")).IsSuccessStatusCode && (await guest.GetAsync("/sw.js")).IsSuccessStatusCode
            && (await guest.GetAsync("/icon-512.png")).IsSuccessStatusCode
            && (await guest.GetStringAsync("/")).Contains("manifest.webmanifest"));
        Check("Tablet einrichten: nur mit Admin-Daten",
            (await guest.PostAsJsonAsync("/api/tablet/pair", new { username = "dora", password = "Dora-Test-12345", name = "x" })).StatusCode == HttpStatusCode.Forbidden
            && (await guest.PostAsJsonAsync("/api/tablet/pair", new { username = "admin", password = "falsch", name = "x" })).StatusCode == HttpStatusCode.Unauthorized);
        var pair = await guest.PostAsJsonAsync("/api/tablet/pair", new { username = "admin", password = "Admin-Test-123", name = "Pausenraum" });
        var tabletToken = (await pair.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        Check("Tablet eingerichtet", pair.IsSuccessStatusCode && tabletToken.Length > 30);
        using var tablet = Client();
        Check("Ohne Geräte-Token kein Zugriff", (await tablet.GetAsync("/api/tablet/people")).StatusCode == HttpStatusCode.Unauthorized);
        tablet.DefaultRequestHeaders.Add("X-Tablet-Token", tabletToken);
        Check("Tablet zeigt nur Personen mit PIN (Dora noch nicht)",
            (await tablet.GetFromJsonAsync<JsonElement>("/api/tablet/people")).EnumerateArray().All(p => p.GetProperty("userId").GetInt32() != doraNew.User.Id));
        Check("PIN: zu einfach oder falsches Passwort abgelehnt",
            (await dora.PostAsJsonAsync("/api/settings/pin", new { pin = "1234", password = "Dora-Test-12345" })).StatusCode == HttpStatusCode.BadRequest
            && (await dora.PostAsJsonAsync("/api/settings/pin", new { pin = "1111", password = "Dora-Test-12345" })).StatusCode == HttpStatusCode.BadRequest
            && (await dora.PostAsJsonAsync("/api/settings/pin", new { pin = "2580", password = "falsch" })).StatusCode == HttpStatusCode.BadRequest);
        Check("Dora legt PIN 2580 fest",
            (await dora.PostAsJsonAsync("/api/settings/pin", new { pin = "2580", password = "Dora-Test-12345" })).IsSuccessStatusCode
            && (await dora.GetFromJsonAsync<JsonElement>("/api/me")).GetProperty("hasPin").GetBoolean()
            && (await tablet.GetFromJsonAsync<JsonElement>("/api/tablet/people")).EnumerateArray().Any(p => p.GetProperty("userId").GetInt32() == doraNew.User.Id));
        Check("Falsche PIN abgelehnt",
            (await tablet.PostAsJsonAsync("/api/tablet/login", new { userId = doraNew.User.Id, pin = "0000" })).StatusCode == HttpStatusCode.Unauthorized);
        var tlogin = await tablet.PostAsJsonAsync("/api/tablet/login", new { userId = doraNew.User.Id, pin = "2580" });
        var tsession = (await tlogin.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("session").GetString();
        Check("Richtige PIN: angemeldet", tlogin.IsSuccessStatusCode && !string.IsNullOrEmpty(tsession));
        var tcat = await tablet.GetFromJsonAsync<JsonElement>("/api/tablet/catalog");
        Check("Tablet-Sortiment enthält Club Mate",
            tcat.GetProperty("articles").EnumerateArray().Any(a => a.GetProperty("id").GetInt32() == clubMate));
        var torder = await tablet.PostAsJsonAsync("/api/tablet/order", new { session = tsession, lines = new[] { new { articleId = clubMate, quantity = 2 } } });
        Check("Bestellung am Tablet wird Dora gebucht", torder.IsSuccessStatusCode
            && (await dora.GetFromJsonAsync<JsonElement>("/api/orders")).EnumerateArray().Any(o => o.GetProperty("items")[0].GetProperty("quantity").GetInt32() == 2));
        Check("… danach automatisch abgemeldet",
            (await tablet.PostAsJsonAsync("/api/tablet/order", new { session = tsession, lines = new[] { new { articleId = clubMate, quantity = 1 } } })).StatusCode == HttpStatusCode.Unauthorized);
        for (var i = 0; i < 5; i++) await tablet.PostAsJsonAsync("/api/tablet/login", new { userId = doraNew.User.Id, pin = "9999" });
        var locked = await tablet.PostAsJsonAsync("/api/tablet/login", new { userId = doraNew.User.Id, pin = "2580" });
        Check("5 falsche PINs sperren die PIN", locked.StatusCode == HttpStatusCode.Unauthorized
            && (await locked.Content.ReadAsStringAsync()).Contains("Zu viele"));
        Check("Admin löscht Doras PIN → nicht mehr am Tablet",
            (await admin.PostAsync($"/api/admin/customers/{doraNew.User.Id}/pin/remove", null)).IsSuccessStatusCode
            && (await tablet.GetFromJsonAsync<JsonElement>("/api/tablet/people")).EnumerateArray().All(p => p.GetProperty("userId").GetInt32() != doraNew.User.Id));
        var tabletId = (await admin.GetFromJsonAsync<JsonElement>("/api/admin/tablets")).EnumerateArray().First().GetProperty("id").GetInt32();
        Check("Admin entfernt das Tablet → Token ungültig",
            (await admin.PostAsync($"/api/admin/tablets/{tabletId}/revoke", null)).IsSuccessStatusCode
            && (await tablet.GetAsync("/api/tablet/device")).StatusCode == HttpStatusCode.Unauthorized);
        Check("Rechte: Kunde sieht keine Tablet-Geräte", (await dora.GetAsync("/api/admin/tablets")).StatusCode == HttpStatusCode.Forbidden);

        var priv = await guest.GetFromJsonAsync<JsonElement>("/api/privacy");
        Check("Datenschutz ohne Login lesbar (Vorlage)",
            priv.GetProperty("isTemplate").GetBoolean() && priv.GetProperty("text").GetString()!.Contains("Datenschutzerklärung"));
        Check("Rechte: Kunde kann Datenschutz nicht ändern",
            (await customer.PostAsJsonAsync("/api/admin/privacy", new { text = new string('x', 50) })).StatusCode == HttpStatusCode.Forbidden);
        Check("Inhaber speichert eigene Datenschutzerklärung",
            (await admin.PostAsJsonAsync("/api/admin/privacy", new { text = "# Datenschutz\n\nVerantwortlich: Test Kiosk, test@example.org" })).IsSuccessStatusCode
            && (await guest.GetFromJsonAsync<JsonElement>("/api/privacy")).GetProperty("text").GetString()!.Contains("test@example.org"));
        Check("Vorlage wiederherstellen",
            (await admin.PostAsync("/api/admin/privacy/reset", null)).IsSuccessStatusCode
            && (await guest.GetFromJsonAsync<JsonElement>("/api/privacy")).GetProperty("isTemplate").GetBoolean());

        await users.SetLockedAsync(userId, true, "test");
        Check("Gesperrter Kunde verliert sofort den Zugang", (await customer.GetAsync("/api/me")).StatusCode == HttpStatusCode.Unauthorized);
        await host.StopAsync();
    }
}
try { Directory.Delete(webDataDir, true); } catch { /* egal */ }

SqliteConnection.ClearAllPools();
try { File.Delete(path); } catch { /* egal */ }

Console.WriteLine(failures == 0 ? "\nAlle Prüfungen bestanden." : $"\n{failures} Prüfung(en) fehlgeschlagen.");
return failures;

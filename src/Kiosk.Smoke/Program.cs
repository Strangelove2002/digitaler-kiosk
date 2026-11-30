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
await using (var con = new SqliteConnection($"Data Source={oldPath}"))
{
    // Zustand vor Paket 1 nachstellen: Spalten fehlen, Version 0
    await con.OpenAsync();
    await using var cmd = con.CreateCommand();
    cmd.CommandText = """
        ALTER TABLE Users DROP COLUMN Theme; ALTER TABLE Users DROP COLUMN AvatarFile; ALTER TABLE Users DROP COLUMN CreditLimit;
        DROP TABLE PaymentAllocations; DROP TABLE Payments; DROP TABLE DebtAdjustments;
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
// Paket 1: Rechte und Upload über echte HTTP-Aufrufe
// =====================================================================
Console.WriteLine("\n--- Rechte und Upload (HTTP) ---");
var avatarDir = Path.Combine(Path.GetTempPath(), $"kiosk-av-{Guid.NewGuid():N}");
await using (var host = new KioskWebHost(articles, orders, users, stock, new AuditService(factory), new AvatarStore(avatarDir), new DebtService(factory)))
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

        await users.SetLockedAsync(userId, true, "test");
        Check("Gesperrter Kunde verliert sofort den Zugang", (await customer.GetAsync("/api/me")).StatusCode == HttpStatusCode.Unauthorized);
        await host.StopAsync();
    }
}
try { Directory.Delete(avatarDir, true); } catch { /* egal */ }

SqliteConnection.ClearAllPools();
try { File.Delete(path); } catch { /* egal */ }

Console.WriteLine(failures == 0 ? "\nAlle Prüfungen bestanden." : $"\n{failures} Prüfung(en) fehlgeschlagen.");
return failures;

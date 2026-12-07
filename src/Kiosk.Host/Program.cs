// Startbare Anwendung (Konsole). Läuft unter Windows und Linux (z. B. als systemd-Dienst).
using System.Runtime.InteropServices;
using Kiosk.Core.Services;
using Kiosk.Data;
using Kiosk.Data.Services;
using Kiosk.Web;

var settings = ServerSettings.Load();
var demo = false;
var resetAdmin = false;
string? newCustomer = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--lan": settings.LanAccess = true; settings.Save(); break;
        case "--local": settings.LanAccess = false; settings.Save(); break;
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p):
            settings.Port = p; settings.Save(); i++; break;
        case "--demo": demo = true; break;
        case "--reset-admin": resetAdmin = true; break;
        case "--add-customer" when i + 1 < args.Length: newCustomer = args[++i]; break;
        default:
            Console.WriteLine($"Unbekannte Option: {args[i]}");
            Console.WriteLine("Optionen: --lan | --local | --port <Nr> | --demo | --add-customer <name> | --reset-admin");
            return 2;
    }
}

var dbPath = DatabaseBootstrapper.DefaultDbPath();
var factory = new KioskDbContextFactory(DatabaseBootstrapper.BuildOptions(dbPath));
var passwords = new PasswordService();
var options = new Kiosk.Core.KioskOptions();

await using (var db = factory.CreateDbContext())
{
    var initial = await DatabaseBootstrapper.InitializeAsync(db, passwords, Console.WriteLine);
    if (initial is not null)
    {
        Console.WriteLine("==============================================================");
        Console.WriteLine(" Erster Start: Admin-Konto angelegt");
        Console.WriteLine($"   Benutzer:  admin");
        Console.WriteLine($"   Passwort:  {initial}   (wird nur dieses eine Mal angezeigt!)");
        Console.WriteLine("==============================================================");
    }
}

var articles = new ArticleService(factory);
var stock = new StockService(factory, options);
var orders = new OrderService(factory, options);
var users = new UserService(factory, passwords);

if (demo && (await articles.ListAsync()).Count == 0)
{
    var cats = await articles.GetCategoriesAsync();
    int Cat(string name) => cats.FirstOrDefault(c => c.Name == name)?.Id ?? cats[0].Id;
    async Task Add(string name, string cat, decimal price, int qty, int min, decimal cost, decimal? sale = null)
    {
        var r = await articles.CreateAsync(new ArticleInput(name, Cat(cat), price, min, qty, cost), "System");
        if (r.Ok && sale is not null) await articles.SetSaleAsync(r.Value!.Id, sale, true, null, null, "System");
    }
    await Add("Schokoriegel", "Süßigkeiten", 1.20m, 24, 5, 0.65m, 0.90m);
    await Add("Gummibärchen", "Süßigkeiten", 1.50m, 12, 4, 0.85m);
    await Add("Cola 0,5 l", "Getränke", 1.80m, 18, 6, 0.95m);
    await Add("Mineralwasser 0,5 l", "Getränke", 1.00m, 30, 8, 0.35m);
    await Add("Chips Paprika", "Snacks", 2.20m, 3, 4, 1.80m, 1.70m);   // Angebot unter Einkaufspreis (Beispiel)
    await Add("Salzstangen", "Snacks", 1.30m, 0, 3, 0.60m);
    Console.WriteLine("Demo-Artikel angelegt.");
    newCustomer ??= "kunde";
}

if (resetAdmin)
{
    var admin = (await users.ListAsync(Kiosk.Core.Models.UserRole.Admin)).OrderByDescending(u => u.IsOwner).First();
    var pw = await users.ResetPasswordAsync(admin.Id, "System");
    Console.WriteLine($"Neues Passwort für '{admin.Username}': {pw.Value}  (beim nächsten Login ändern)");
}

if (newCustomer is not null)
{
    var r = await users.CreateCustomerAsync(newCustomer, newCustomer, "System");
    if (r.Ok)
    {
        Console.WriteLine("--------------------------------------------------------------");
        Console.WriteLine($" Kunde angelegt:  {r.Value!.User.Username}  /  {r.Value.InitialPassword}");
        Console.WriteLine(" (Beim ersten Login muss ein neues Passwort gewählt werden.)");
        Console.WriteLine("--------------------------------------------------------------");
    }
    else Console.WriteLine($"Kunde nicht angelegt: {r.Error}");
}

await using var host = new KioskWebHost(articles, orders, users, stock, new AuditService(factory),
    new AvatarStore(Path.Combine(Path.GetDirectoryName(dbPath)!, "avatars")), new DebtService(factory),
    new ReportService(factory), new FavoriteService(factory), new SupplierService(factory, articles, stock), new RatingService(factory), new WishService(factory),
    new CommunityService(factory, orders), new TabletService(factory, passwords));
var started = await host.StartAsync(settings);
if (!started.Ok)
{
    Console.WriteLine($"\nFEHLER: {started.Error}");
    Console.WriteLine("Tipp: Mit  --port 5081  einen anderen Port festlegen.");
    return 1;
}

Console.WriteLine($"\nDigitaler Kiosk läuft ({(settings.LanAccess ? "Netzwerkzugriff AN" : "nur dieser PC")}).");
Console.WriteLine($"  Auf diesem PC:  http://localhost:{settings.Port}");
if (settings.LanAccess)
    foreach (var url in NetworkInfo.GetLanUrls(settings.Port)) Console.WriteLine($"  Im Netzwerk:    {url}");
else
    Console.WriteLine("  Für andere Geräte im Netzwerk: einmal mit  --lan  starten.");
Console.WriteLine("\nBeenden mit Strg+C.");

// Tägliche Sicherung der Datenbank (backups/taeglich-JJJJMMTT.db, 14 Tage aufbewahrt)
using var backupStop = new CancellationTokenSource();
var backupLoop = DailyBackup.LoopAsync(dbPath, () => Kiosk.Core.KioskTime.ToLocal(DateTime.UtcNow).Date,
    msg => Console.WriteLine(msg), backupStop.Token);

var done = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.TrySetResult(); };
// Linux-Dienst (systemctl stop) bzw. Herunterfahren: sauber beenden statt hart abbrechen
using var onSigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; done.TrySetResult(); });
await done.Task;
backupStop.Cancel();
await backupLoop;
await host.StopAsync();
Console.WriteLine("Server beendet.");
return 0;

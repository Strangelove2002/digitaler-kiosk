using Kiosk.Core.Models;
using Kiosk.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data;

public static class DatabaseBootstrapper
{
    /// <summary>Standardpfad: %LOCALAPPDATA%\DigitalerKiosk\kiosk.db</summary>
    public static string DefaultDbPath()
    {
        // KIOSK_DATA_DIR legt den Datenordner fest (z. B. /var/lib/kiosk unter Linux).
        // Ohne Angabe: %LOCALAPPDATA%\DigitalerKiosk (Windows) bzw. ~/.local/share/DigitalerKiosk (Linux).
        var custom = Environment.GetEnvironmentVariable("KIOSK_DATA_DIR");
        var dir = !string.IsNullOrWhiteSpace(custom)
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DigitalerKiosk");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "kiosk.db");
    }

    public static DbContextOptions<KioskDbContext> BuildOptions(string dbPath) =>
        new DbContextOptionsBuilder<KioskDbContext>().UseSqlite($"Data Source={dbPath};Pooling=True").Options;

    /// <summary>
    /// Legt die Datenbank an (falls nötig) und erzeugt beim allerersten Start einen Admin
    /// mit zufälligem Passwort. Gibt dieses Passwort einmalig zurück, sonst null.
    /// </summary>
    public static async Task<string?> InitializeAsync(KioskDbContext db, PasswordService passwords, Action<string>? log = null)
    {
        var created = await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        // Bestehende Datenbanken auf den aktuellen Stand bringen (mit Sicherung vorher).
        await SchemaMigrator.MigrateAsync(db, created, log);

        if (await db.Users.AnyAsync(u => u.Role == UserRole.Admin))
        {
            // Sicherheitsnetz: Es gibt immer genau einen Inhaber (das älteste Admin-Konto)
            if (!await db.Users.AnyAsync(u => u.IsOwner))
            {
                var first = await db.Users.Where(u => u.Role == UserRole.Admin).OrderBy(u => u.Id).FirstAsync();
                first.IsOwner = true;
                await db.SaveChangesAsync();
            }
            return null;
        }

        var initial = PasswordService.GeneratePassword();
        db.Users.Add(new User
        {
            Username = "admin",
            DisplayName = "Administrator",
            Role = UserRole.Admin,
            IsOwner = true,
            PasswordHash = passwords.Hash(initial),
            MustChangePassword = true
        });

        if (!await db.Categories.AnyAsync())
            db.Categories.AddRange(new Category { Name = "Süßigkeiten" }, new Category { Name = "Getränke" }, new Category { Name = "Snacks" });

        db.AuditLog.Add(new AuditEntry { Actor = "System", Action = "Ersteinrichtung", Details = "Admin-Konto angelegt" });
        await db.SaveChangesAsync();
        return initial;
    }
}

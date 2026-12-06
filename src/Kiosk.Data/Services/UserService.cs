using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Kiosk.Core;
using Kiosk.Core.Models;
using Kiosk.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public record NewAccount(User User, string InitialPassword);

public class UserService
{
    private readonly IDbContextFactory<KioskDbContext> _factory;
    private readonly PasswordService _passwords;

    // Einfacher Schutz gegen Passwort-Raten im Netzwerk: 5 Fehlversuche, dann 5 Minuten Pause.
    private static readonly ConcurrentDictionary<string, (int Count, DateTime LockedUntil)> Failures = new();
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(5);
    private static readonly Regex UsernameRx = new("^[a-z0-9._-]{3,32}$", RegexOptions.Compiled);

    public UserService(IDbContextFactory<KioskDbContext> factory, PasswordService passwords)
    {
        _factory = factory;
        _passwords = passwords;
    }

    public async Task<Result<NewAccount>> CreateCustomerAsync(string username, string displayName, string actor)
    {
        var name = (username ?? "").Trim().ToLowerInvariant();
        if (!UsernameRx.IsMatch(name))
            return Result<NewAccount>.Fail("Der Benutzername braucht 3–32 Zeichen: Kleinbuchstaben, Ziffern, Punkt, Unterstrich oder Bindestrich.");

        await using var db = _factory.CreateDbContext();
        if (await db.Users.AnyAsync(u => u.Username == name))
            return Result<NewAccount>.Fail("Dieser Benutzername ist bereits vergeben.");

        var pw = PasswordService.GeneratePassword();
        var user = new User
        {
            Username = name,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
            Role = UserRole.Customer,
            PasswordHash = _passwords.Hash(pw),
            MustChangePassword = true
        };
        db.Users.Add(user);
        Audit.Add(db, actor, "Kundenanlage", details: $"Benutzer {name}");
        await db.SaveChangesAsync();
        return Result<NewAccount>.Success(new NewAccount(user, pw));
    }

    public async Task<Result> UpdateDisplayNameAsync(int userId, string displayName, string actor)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return Result.Fail("Bitte einen Anzeigenamen angeben.");
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        u.DisplayName = displayName.Trim();
        Audit.Add(db, actor, "Kundenänderung", details: $"Benutzer {u.Username}: Anzeigename geändert");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Nutzer ändert seinen eigenen Anzeigenamen. Der Benutzername (Anmeldung, Bestellungen) bleibt.
    /// Damit sich niemand als jemand anderes ausgibt, darf der Name keinem anderen Benutzer- oder Anzeigenamen gleichen.</summary>
    public async Task<Result> ChangeOwnDisplayNameAsync(int userId, string? displayName)
    {
        var name = string.Join(' ', (displayName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length < 2) return Result.Fail("Der Anzeigename muss mindestens 2 Zeichen lang sein.");
        if (name.Length > 40) return Result.Fail("Der Anzeigename darf höchstens 40 Zeichen lang sein.");
        if (name.Any(char.IsControl)) return Result.Fail("Der Anzeigename enthält ungültige Zeichen.");
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        if (u.DisplayName == name) return Result.Success();
        var lower = name.ToLowerInvariant();
        var others = await db.Users.Where(x => x.Id != userId).Select(x => new { x.Username, x.DisplayName }).ToListAsync();
        if (others.Any(o => o.Username.ToLowerInvariant() == lower || (o.DisplayName ?? "").ToLowerInvariant() == lower))
            return Result.Fail("Diesen Namen verwendet schon jemand anderes.");
        var old = u.DisplayName;
        u.DisplayName = name;
        Audit.Add(db, u.Username, "Anzeigename geändert", details: $"Benutzer {u.Username}: „{old}“ → „{name}“");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> SetLockedAsync(int userId, bool locked, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        if (u.IsOwner) return Result.Fail("Das Inhaber-Konto kann nicht gesperrt werden.");
        u.IsLocked = locked;
        Audit.Add(db, actor, locked ? "Konto gesperrt" : "Konto freigegeben", details: $"Benutzer {u.Username}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Setzt ein neues Zufallspasswort. Es wird nur hier einmalig zurückgegeben, nicht protokolliert.</summary>
    public async Task<Result<string>> ResetPasswordAsync(int userId, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result<string>.Fail("Benutzer nicht gefunden.");
        var pw = PasswordService.GeneratePassword();
        u.PasswordHash = _passwords.Hash(pw);
        u.MustChangePassword = true;
        Failures.TryRemove(u.Username, out _);
        Audit.Add(db, actor, "Passwort-Reset", details: $"Benutzer {u.Username}");
        await db.SaveChangesAsync();
        return Result<string>.Success(pw);
    }

    public async Task<Result<User>> AuthenticateAsync(string username, string password)
    {
        var name = (username ?? "").Trim().ToLowerInvariant();
        if (Failures.TryGetValue(name, out var f) && f.LockedUntil > DateTime.UtcNow)
            return Result<User>.Fail("Zu viele Fehlversuche. Bitte in einigen Minuten erneut versuchen.");

        await using var db = _factory.CreateDbContext();
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Username == name);

        if (u is null || !_passwords.Verify(u.PasswordHash, password ?? ""))
        {
            Failures.AddOrUpdate(name,
                _ => (1, DateTime.MinValue),
                (_, old) => old.Count + 1 >= MaxFailures
                    ? (0, DateTime.UtcNow + LockDuration)
                    : (old.Count + 1, DateTime.MinValue));
            return Result<User>.Fail("Benutzername oder Passwort ist falsch.");
        }
        if (u.IsLocked) return Result<User>.Fail("Dein Konto ist gesperrt. Bitte melde dich beim Kiosk-Betreiber.");

        Failures.TryRemove(name, out _);
        return Result<User>.Success(u);
    }

    public async Task<Result> ChangePasswordAsync(int userId, string oldPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 8)
            return Result.Fail("Das neue Passwort braucht mindestens 8 Zeichen.");
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        if (!_passwords.Verify(u.PasswordHash, oldPassword ?? "")) return Result.Fail("Das bisherige Passwort ist falsch.");
        if (oldPassword == newPassword) return Result.Fail("Das neue Passwort muss sich vom alten unterscheiden.");
        u.PasswordHash = _passwords.Hash(newPassword);
        u.MustChangePassword = false;
        Audit.Add(db, u.Username, "Passwort geändert");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> SetThemeAsync(int userId, ThemePreference theme)
    {
        if (!Enum.IsDefined(theme)) return Result.Fail("Unbekannte Darstellung.");
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        u.Theme = theme;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Setzt (oder entfernt mit null) das Profilbild. Gibt den bisherigen Dateinamen zurück, damit er gelöscht werden kann.</summary>
    public async Task<Result<string?>> SetAvatarAsync(int userId, string? fileName, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result<string?>.Fail("Benutzer nicht gefunden.");
        var old = u.AvatarFile;
        u.AvatarFile = fileName;
        Audit.Add(db, actor, fileName is null ? "Profilbild entfernt" : "Profilbild geändert", details: $"Benutzer {u.Username}");
        await db.SaveChangesAsync();
        return Result<string?>.Success(old);
    }

    /// <summary>
    /// Darf <paramref name="actorId"/> das Konto <paramref name="targetId"/> verwalten (sperren, Passwort zurücksetzen)?
    /// Das Inhaber-Konto verwaltet nur der Inhaber selbst, andere Admin-Konten nur der Inhaber.
    /// </summary>
    public async Task<Result> CanManageAsync(int actorId, int targetId)
    {
        await using var db = _factory.CreateDbContext();
        var actor = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == actorId);
        var target = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetId);
        if (actor is null || target is null) return Result.Fail("Benutzer nicht gefunden.");
        if (target.IsOwner && actor.Id != target.Id) return Result.Fail("Das Inhaber-Konto kann nur vom Inhaber selbst geändert werden.");
        if (target.Role == UserRole.Admin && !actor.IsOwner && actor.Id != target.Id)
            return Result.Fail("Andere Administratoren kann nur der Inhaber ändern.");
        return Result.Success();
    }

    /// <summary>Admin-Rechte geben (jeder Admin) oder entziehen (nur der Inhaber, nie beim Inhaber selbst).</summary>
    public async Task<Result> SetAdminAsync(int actorId, int targetId, bool admin)
    {
        await using var db = _factory.CreateDbContext();
        var actor = await db.Users.FirstOrDefaultAsync(u => u.Id == actorId);
        var target = await db.Users.FirstOrDefaultAsync(u => u.Id == targetId);
        if (actor is null || target is null) return Result.Fail("Benutzer nicht gefunden.");
        if (actor.Role != UserRole.Admin || actor.IsLocked) return Result.Fail("Keine Berechtigung.");
        if (admin)
        {
            if (target.Role == UserRole.Admin) return Result.Success();
            if (target.IsLocked) return Result.Fail("Gesperrte Konten können keine Admin-Rechte bekommen.");
            target.Role = UserRole.Admin;
            Audit.Add(db, actor.Username, "Admin-Rechte vergeben", details: $"Benutzer {target.Username}");
        }
        else
        {
            if (target.Role != UserRole.Admin) return Result.Success();
            if (target.IsOwner) return Result.Fail("Dem Inhaber können die Admin-Rechte nicht entzogen werden.");
            if (!actor.IsOwner) return Result.Fail("Nur der Inhaber kann Admin-Rechte entziehen.");
            target.Role = UserRole.Customer;
            Audit.Add(db, actor.Username, "Admin-Rechte entzogen", details: $"Benutzer {target.Username}");
        }
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> SetSupplierAsync(int targetId, bool supplier, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == targetId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        if (u.IsSupplier == supplier) return Result.Success();
        u.IsSupplier = supplier;
        Audit.Add(db, actor, supplier ? "Lieferant freigeschaltet" : "Lieferant entfernt", details: $"Benutzer {u.Username}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<User?> GetAsync(int id)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
    }

    public async Task<List<User>> ListAsync(UserRole? role = null)
    {
        await using var db = _factory.CreateDbContext();
        var q = db.Users.AsNoTracking().AsQueryable();
        if (role is not null) q = q.Where(u => u.Role == role);
        return await q.OrderBy(u => u.Username).ToListAsync();
    }
}

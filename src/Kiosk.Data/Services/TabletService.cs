using System.Security.Cryptography;
using System.Text;
using Kiosk.Core;
using Kiosk.Core.Models;
using Kiosk.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

/// <summary>
/// Kiosk-Tablet-Modus: Ein Gerät am Kiosk wird einmalig von einem Admin eingerichtet (Geräte-Token).
/// Kund:innen tippen dort ihren Namen an und bestätigen mit ihrer persönlichen PIN.
/// </summary>
public class TabletService
{
    public const int MaxPinFailures = 5;
    public static readonly TimeSpan PinLock = TimeSpan.FromMinutes(5);
    private readonly IDbContextFactory<KioskDbContext> _factory;
    private readonly PasswordService _passwords;

    public TabletService(IDbContextFactory<KioskDbContext> factory, PasswordService passwords)
    {
        _factory = factory;
        _passwords = passwords;
    }

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    // ---------------- Geräte ----------------
    public async Task<(TabletDevice Device, string Token)> PairAsync(string? name, string actor)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Kiosk-Tablet" : name.Trim();
        if (name.Length > 60) name = name[..60];
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        await using var db = _factory.CreateDbContext();
        var d = new TabletDevice { Name = name, TokenHash = HashToken(token), CreatedBy = actor, LastSeenAt = DateTime.UtcNow };
        db.TabletDevices.Add(d);
        Audit.Add(db, actor, "Tablet eingerichtet", null, details: name);
        await db.SaveChangesAsync();
        return (d, token);
    }

    public async Task<TabletDevice?> ValidateAsync(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100) return null;
        var hash = HashToken(token);
        await using var db = _factory.CreateDbContext();
        var d = await db.TabletDevices.FirstOrDefaultAsync(x => x.TokenHash == hash && !x.Revoked);
        if (d is null) return null;
        if (d.LastSeenAt is null || d.LastSeenAt < DateTime.UtcNow.AddMinutes(-1))
        {
            d.LastSeenAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        return d;
    }

    public async Task<List<TabletDevice>> ListAsync()
    {
        await using var db = _factory.CreateDbContext();
        return await db.TabletDevices.AsNoTracking().OrderBy(d => d.Revoked).ThenByDescending(d => d.LastSeenAt).ToListAsync();
    }

    public async Task<Result> RevokeAsync(int id, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var d = await db.TabletDevices.FirstOrDefaultAsync(x => x.Id == id);
        if (d is null) return Result.Fail("Gerät nicht gefunden.");
        if (d.Revoked) return Result.Success();
        d.Revoked = true;
        Audit.Add(db, actor, "Tablet entfernt", null, details: d.Name);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    // ---------------- PIN ----------------
    public static string? CheckPin(string? pin)
    {
        pin = pin?.Trim() ?? "";
        if (pin.Length is < 4 or > 6 || !pin.All(char.IsAsciiDigit)) return "Die PIN muss aus 4 bis 6 Ziffern bestehen.";
        if (pin.Distinct().Count() == 1) return "Bitte keine PIN aus lauter gleichen Ziffern.";
        var up = pin.Zip(pin.Skip(1)).All(p => p.Second - p.First == 1);
        var down = pin.Zip(pin.Skip(1)).All(p => p.First - p.Second == 1);
        if (up || down) return "Bitte keine Zahlenreihe wie 1234 als PIN.";
        return null;
    }

    public async Task<Result> SetPinAsync(int userId, string? password, string? pin)
    {
        if (CheckPin(pin) is { } problem) return Result.Fail(problem);
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        if (!_passwords.Verify(u.PasswordHash, password ?? "")) return Result.Fail("Das Passwort stimmt nicht.");
        u.PinHash = _passwords.Hash(pin!.Trim());
        u.PinFailures = 0;
        u.PinLockedUntil = null;
        Audit.Add(db, u.Username, "Tablet-PIN gesetzt", null, details: $"Benutzer {u.Username}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> RemovePinAsync(int userId, string actor)
    {
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null) return Result.Fail("Benutzer nicht gefunden.");
        if (u.PinHash is null) return Result.Success();
        u.PinHash = null; u.PinFailures = 0; u.PinLockedUntil = null;
        Audit.Add(db, actor, "Tablet-PIN entfernt", null, details: $"Benutzer {u.Username}");
        await db.SaveChangesAsync();
        return Result.Success();
    }

    /// <summary>Wer am Tablet auswählbar ist: aktive Konten mit PIN.</summary>
    public async Task<List<User>> PeopleAsync()
    {
        await using var db = _factory.CreateDbContext();
        return await db.Users.AsNoTracking().Where(u => !u.IsLocked && u.PinHash != null)
            .OrderBy(u => u.DisplayName).ThenBy(u => u.Username).ToListAsync();
    }

    public async Task<bool> HasPinAsync(int userId)
    {
        await using var db = _factory.CreateDbContext();
        return await db.Users.AnyAsync(u => u.Id == userId && u.PinHash != null && !u.IsLocked);
    }

    /// <summary>PIN prüfen; nach 5 Fehlversuchen ist die PIN 5 Minuten gesperrt.</summary>
    public async Task<Result<User>> VerifyPinAsync(int userId, string? pin, string deviceName)
    {
        await using var db = _factory.CreateDbContext();
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == userId);
        if (u is null || u.IsLocked || u.PinHash is null) return Result<User>.Fail("Dieses Konto ist am Tablet nicht verfügbar.");
        var now = DateTime.UtcNow;
        if (u.PinLockedUntil > now)
            return Result<User>.Fail($"Zu viele falsche Versuche. Bitte in {Math.Ceiling((u.PinLockedUntil.Value - now).TotalMinutes)} Minuten erneut versuchen.");
        if (!_passwords.Verify(u.PinHash, (pin ?? "").Trim()))
        {
            u.PinFailures++;
            if (u.PinFailures >= MaxPinFailures)
            {
                u.PinFailures = 0;
                u.PinLockedUntil = now + PinLock;
                Audit.Add(db, deviceName, "Tablet-PIN gesperrt", null, details: $"Benutzer {u.Username}: {MaxPinFailures} Fehlversuche");
            }
            await db.SaveChangesAsync();
            return Result<User>.Fail("Die PIN stimmt nicht.");
        }
        u.PinFailures = 0; u.PinLockedUntil = null;
        await db.SaveChangesAsync();
        return Result<User>.Success(u);
    }
}

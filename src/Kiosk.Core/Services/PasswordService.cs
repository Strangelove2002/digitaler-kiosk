using System.Security.Cryptography;
using Kiosk.Core.Models;
using Microsoft.AspNetCore.Identity;

namespace Kiosk.Core.Services;

/// <summary>Passwort-Hashing (PBKDF2 über den ASP.NET-Core-Identity-Hasher).</summary>
public class PasswordService
{
    private readonly PasswordHasher<User> _hasher = new();

    public string Hash(string password) => _hasher.HashPassword(new User(), password);

    public bool Verify(string hash, string password) =>
        _hasher.VerifyHashedPassword(new User(), hash, password) != PasswordVerificationResult.Failed;

    /// <summary>Zufälliges, gut tippbares Passwort (ohne verwechselbare Zeichen).</summary>
    public static string GeneratePassword(int length = 12)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
        return string.Create(length, chars, (span, c) =>
        {
            for (int i = 0; i < span.Length; i++) span[i] = c[RandomNumberGenerator.GetInt32(c.Length)];
        });
    }
}

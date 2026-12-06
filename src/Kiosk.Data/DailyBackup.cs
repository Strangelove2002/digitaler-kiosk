using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Kiosk.Data;

/// <summary>
/// Tägliche Sicherung der Datenbank in den Ordner „backups“ (neben kiosk.db).
/// Pro Tag eine Datei „taeglich-JJJJMMTT.db“; ältere als <c>keepDays</c> werden gelöscht.
/// Die Sicherungen vor Updates („vor-update-…“) bleiben unberührt.
/// </summary>
public static class DailyBackup
{
    public const int DefaultKeepDays = 14;
    private const string Prefix = "taeglich-";

    public static string BackupFolder(string dbPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dbPath))!, "backups");

    /// <summary>Legt die heutige Sicherung an (falls noch nicht vorhanden) und räumt alte auf.
    /// Rückgabe: Pfad der neu angelegten Sicherung oder null, wenn es heute schon eine gab.</summary>
    public static async Task<string?> RunAsync(string dbPath, DateTime today, int keepDays = DefaultKeepDays)
    {
        var dir = BackupFolder(dbPath);
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"{Prefix}{today:yyyyMMdd}.db");
        string? created = null;
        if (!File.Exists(target))
        {
            var tmp = target + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            await using (var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
            {
                await con.OpenAsync();
                await using var cmd = con.CreateCommand();
                cmd.CommandText = "VACUUM INTO $target";
                cmd.Parameters.AddWithValue("$target", tmp);
                await cmd.ExecuteNonQueryAsync();
            }
            File.Move(tmp, target);
            created = target;
        }

        var cutoff = today.Date.AddDays(-(keepDays - 1));
        foreach (var f in Directory.GetFiles(dir, Prefix + "*.db"))
        {
            var stamp = Path.GetFileNameWithoutExtension(f)[Prefix.Length..];
            if (DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d < cutoff)
                try { File.Delete(f); } catch { /* beim nächsten Mal */ }
        }
        return created;
    }

    /// <summary>Läuft im Hintergrund: beim Start und danach stündlich prüfen, ob die heutige Sicherung existiert.</summary>
    public static async Task LoopAsync(string dbPath, Func<DateTime> localToday, Action<string> log, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                var created = await RunAsync(dbPath, localToday());
                if (created is not null) log($"Tägliche Sicherung angelegt: {created}");
            }
            catch (Exception ex) { log($"WARNUNG: Tägliche Sicherung fehlgeschlagen: {ex.Message}"); }
        } while (await SafeWait(timer, ct));
    }

    private static async Task<bool> SafeWait(PeriodicTimer t, CancellationToken ct)
    {
        try { return await t.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; }
    }
}

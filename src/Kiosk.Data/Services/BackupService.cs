using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data.Services;

public class BackupService
{
    private readonly string _dbPath;
    public BackupService(string dbPath) => _dbPath = dbPath;

    /// <summary>Konsistente Sicherung im laufenden Betrieb (SQLite VACUUM INTO).</summary>
    public async Task<string> CreateBackupAsync(string targetFile)
    {
        if (File.Exists(targetFile)) File.Delete(targetFile); // VACUUM INTO verlangt eine neue Datei
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetFile))!);

        await using var con = new SqliteConnection($"Data Source={_dbPath}");
        await con.OpenAsync();
        await using var cmd = con.CreateCommand();
        cmd.CommandText = "VACUUM INTO $target";
        cmd.Parameters.AddWithValue("$target", targetFile);
        await cmd.ExecuteNonQueryAsync();
        return targetFile;
    }

    public static string SuggestedFileName() => $"kiosk-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db";

    /// <summary>
    /// Spielt eine Sicherung zurück. Der Aufrufer muss vorher alle laufenden Zugriffe beenden
    /// (Webserver anhalten). Die bisherige Datenbank wird als .before-restore aufgehoben.
    /// </summary>
    public async Task RestoreAsync(string backupFile)
    {
        // Prüfen, dass es wirklich eine lesbare SQLite-Datei mit unserem Schema ist.
        await using (var test = new SqliteConnection($"Data Source={backupFile};Mode=ReadOnly"))
        {
            await test.OpenAsync();
            await using var cmd = test.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('Users','Articles','Orders')";
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) != 3)
                throw new InvalidOperationException("Die Datei ist keine gültige Kiosk-Sicherung.");
        }

        SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) File.Copy(_dbPath, _dbPath + ".before-restore", overwrite: true);
        foreach (var ext in new[] { "-wal", "-shm" })
            if (File.Exists(_dbPath + ext)) File.Delete(_dbPath + ext);
        File.Copy(backupFile, _dbPath, overwrite: true);
    }
}

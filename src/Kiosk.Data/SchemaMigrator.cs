using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Kiosk.Data;

/// <summary>
/// Versionierte Schema-Migrationen für bestehende Datenbanken. Die Versionsnummer steht in
/// PRAGMA user_version. Vor jeder Migration wird automatisch eine Sicherung im Ordner „backups“ angelegt.
/// Jede Migration läuft in einer Transaktion und ist wiederholbar (prüft vorhandene Spalten).
/// </summary>
public static class SchemaMigrator
{
    private delegate Task Step(SqliteConnection con, SqliteTransaction tx);

    private static readonly (int Version, string Name, Step Apply)[] Steps =
    {
        (1, "Darstellung und Profilbild je Nutzer", async (c, tx) =>
        {
            await AddColumnAsync(c, tx, "Users", "Theme", "INTEGER NOT NULL DEFAULT 0");
            await AddColumnAsync(c, tx, "Users", "AvatarFile", "TEXT NULL");
        }),
        (2, "Offene Zahlungen und Limit", async (c, tx) =>
        {
            await AddColumnAsync(c, tx, "Users", "CreditLimit", "INTEGER NULL");
            await ExecAsync(c, tx, """
                CREATE TABLE IF NOT EXISTS "Payments" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Payments" PRIMARY KEY AUTOINCREMENT,
                    "UserId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE RESTRICT,
                    "Amount" INTEGER NOT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "Method" INTEGER NOT NULL,
                    "Note" TEXT NULL,
                    "RecordedBy" TEXT NOT NULL,
                    "IsReversed" INTEGER NOT NULL DEFAULT 0,
                    "ReversedAt" TEXT NULL,
                    "ReversedBy" TEXT NULL,
                    "ReversalReason" TEXT NULL);
                CREATE INDEX IF NOT EXISTS "IX_Payments_UserId" ON "Payments" ("UserId");
                CREATE INDEX IF NOT EXISTS "IX_Payments_CreatedAt" ON "Payments" ("CreatedAt");
                CREATE TABLE IF NOT EXISTS "DebtAdjustments" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_DebtAdjustments" PRIMARY KEY AUTOINCREMENT,
                    "UserId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE RESTRICT,
                    "Amount" INTEGER NOT NULL,
                    "Reason" TEXT NOT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "Actor" TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS "IX_DebtAdjustments_UserId" ON "DebtAdjustments" ("UserId");
                CREATE TABLE IF NOT EXISTS "PaymentAllocations" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PaymentAllocations" PRIMARY KEY AUTOINCREMENT,
                    "PaymentId" INTEGER NOT NULL REFERENCES "Payments" ("Id") ON DELETE CASCADE,
                    "OrderId" INTEGER NULL REFERENCES "Orders" ("Id") ON DELETE RESTRICT,
                    "AdjustmentId" INTEGER NULL REFERENCES "DebtAdjustments" ("Id") ON DELETE RESTRICT,
                    "Amount" INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS "IX_PaymentAllocations_PaymentId" ON "PaymentAllocations" ("PaymentId");
                CREATE INDEX IF NOT EXISTS "IX_PaymentAllocations_OrderId" ON "PaymentAllocations" ("OrderId");
                CREATE INDEX IF NOT EXISTS "IX_PaymentAllocations_AdjustmentId" ON "PaymentAllocations" ("AdjustmentId");
                """);
        }),
        (3, "Einkaufspreise, Gewinnauswertung und Favoriten", async (c, tx) =>
        {
            await AddColumnAsync(c, tx, "Articles", "PurchasePrice", "INTEGER NULL");
            await AddColumnAsync(c, tx, "OrderItems", "UnitCost", "INTEGER NULL");
            await AddColumnAsync(c, tx, "StockMovements", "UnitCost", "INTEGER NULL");
            await ExecAsync(c, tx, """
                CREATE TABLE IF NOT EXISTS "PurchasePriceHistory" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_PurchasePriceHistory" PRIMARY KEY AUTOINCREMENT,
                    "ArticleId" INTEGER NOT NULL REFERENCES "Articles" ("Id") ON DELETE CASCADE,
                    "Price" INTEGER NULL,
                    "ValidFrom" TEXT NOT NULL,
                    "Actor" TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS "IX_PurchasePriceHistory_ArticleId_ValidFrom" ON "PurchasePriceHistory" ("ArticleId", "ValidFrom");
                CREATE TABLE IF NOT EXISTS "Favorites" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Favorites" PRIMARY KEY AUTOINCREMENT,
                    "UserId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
                    "ArticleId" INTEGER NOT NULL REFERENCES "Articles" ("Id") ON DELETE CASCADE);
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_Favorites_UserId_ArticleId" ON "Favorites" ("UserId", "ArticleId");
                """);
        }),
    };

    public static int LatestVersion => Steps[^1].Version;

    public static async Task MigrateAsync(KioskDbContext db, bool freshlyCreated, Action<string>? log = null)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            var con = (SqliteConnection)db.Database.GetDbConnection();

            // Neu angelegte Datenbank hat bereits das aktuelle Schema.
            if (freshlyCreated)
            {
                await ExecAsync(con, null, $"PRAGMA user_version = {LatestVersion}");
                return;
            }

            var current = Convert.ToInt32(await ScalarAsync(con, null, "PRAGMA user_version"));
            var pending = Steps.Where(s => s.Version > current).ToList();
            if (pending.Count == 0) return;

            var backup = await BackupAsync(con, current);
            log?.Invoke($"Datenbank wird aktualisiert (Version {current} → {LatestVersion}). Sicherung: {backup}");

            foreach (var step in pending)
            {
                await using var tx = (SqliteTransaction)await con.BeginTransactionAsync();
                await step.Apply(con, tx);
                await ExecAsync(con, tx, $"PRAGMA user_version = {step.Version}");
                await tx.CommitAsync();
                log?.Invoke($"  ✓ Version {step.Version}: {step.Name}");
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<string> BackupAsync(SqliteConnection con, int fromVersion)
    {
        var dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(con.DataSource))!, "backups");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"vor-update-v{fromVersion}-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        await using var cmd = con.CreateCommand();
        cmd.CommandText = "VACUUM INTO $target";
        cmd.Parameters.AddWithValue("$target", target);
        await cmd.ExecuteNonQueryAsync();
        return target;
    }

    private static async Task AddColumnAsync(SqliteConnection c, SqliteTransaction tx, string table, string column, string definition)
    {
        await using var check = c.CreateCommand();
        check.Transaction = tx;
        check.CommandText = "SELECT COUNT(*) FROM pragma_table_info($t) WHERE name = $c";
        check.Parameters.AddWithValue("$t", table);
        check.Parameters.AddWithValue("$c", column);
        if (Convert.ToInt32(await check.ExecuteScalarAsync()) > 0) return;
        // Tabellen-/Spaltennamen stammen nur aus diesem Code, nie aus Eingaben.
        await ExecAsync(c, tx, $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {definition}");
    }

    private static async Task ExecAsync(SqliteConnection c, SqliteTransaction? tx, string sql)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(SqliteConnection c, SqliteTransaction? tx, string sql)
    {
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }
}

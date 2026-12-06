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
        (4, "Lieferanten, Inhaber-Rolle und Lieferanten-Abrechnung", async (c, tx) =>
        {
            await AddColumnAsync(c, tx, "Users", "IsOwner", "INTEGER NOT NULL DEFAULT 0");
            await AddColumnAsync(c, tx, "Users", "IsSupplier", "INTEGER NOT NULL DEFAULT 0");
            await AddColumnAsync(c, tx, "Articles", "SupplierId", "INTEGER NULL REFERENCES \"Users\" (\"Id\") ON DELETE SET NULL");
            await ExecAsync(c, tx, """
                CREATE INDEX IF NOT EXISTS "IX_Articles_SupplierId" ON "Articles" ("SupplierId");
                CREATE TABLE IF NOT EXISTS "SupplierRequests" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_SupplierRequests" PRIMARY KEY AUTOINCREMENT,
                    "SupplierId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE RESTRICT,
                    "Type" INTEGER NOT NULL,
                    "Status" INTEGER NOT NULL,
                    "ArticleId" INTEGER NULL REFERENCES "Articles" ("Id") ON DELETE SET NULL,
                    "Name" TEXT NULL,
                    "CategoryId" INTEGER NULL,
                    "SuggestedPrice" INTEGER NULL,
                    "PurchasePrice" INTEGER NULL,
                    "Quantity" INTEGER NULL,
                    "Note" TEXT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "DecidedAt" TEXT NULL,
                    "DecidedBy" TEXT NULL,
                    "DecisionNote" TEXT NULL);
                CREATE INDEX IF NOT EXISTS "IX_SupplierRequests_SupplierId_Status" ON "SupplierRequests" ("SupplierId", "Status");
                CREATE TABLE IF NOT EXISTS "SupplierPayables" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_SupplierPayables" PRIMARY KEY AUTOINCREMENT,
                    "SupplierId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE RESTRICT,
                    "RequestId" INTEGER NULL,
                    "ArticleId" INTEGER NULL,
                    "Description" TEXT NOT NULL,
                    "Quantity" INTEGER NOT NULL,
                    "UnitCost" INTEGER NOT NULL,
                    "Amount" INTEGER NOT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "IsPaid" INTEGER NOT NULL DEFAULT 0,
                    "PaidAt" TEXT NULL,
                    "PaidBy" TEXT NULL,
                    "PaidNote" TEXT NULL);
                CREATE INDEX IF NOT EXISTS "IX_SupplierPayables_SupplierId_IsPaid" ON "SupplierPayables" ("SupplierId", "IsPaid");
                """);
            // Das erste Admin-Konto (bei der Ersteinrichtung „admin“) wird Inhaber
            await ExecAsync(c, tx, """
                UPDATE "Users" SET "IsOwner" = 1
                WHERE "Id" = (SELECT MIN("Id") FROM "Users" WHERE "Role" = 1)
                  AND NOT EXISTS (SELECT 1 FROM "Users" WHERE "IsOwner" = 1);
                """);
        }),
        (5, "Chargen mit eigenem Einkaufspreis und Bewertungen", async (c, tx) =>
        {
            await ExecAsync(c, tx, """
                CREATE TABLE IF NOT EXISTS "StockBatches" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_StockBatches" PRIMARY KEY AUTOINCREMENT,
                    "ArticleId" INTEGER NOT NULL REFERENCES "Articles" ("Id") ON DELETE CASCADE,
                    "ReceivedAt" TEXT NOT NULL,
                    "Quantity" INTEGER NOT NULL,
                    "Remaining" INTEGER NOT NULL,
                    "UnitCost" INTEGER NULL,
                    "Note" TEXT NULL,
                    "Actor" TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS "IX_StockBatches_ArticleId_Remaining" ON "StockBatches" ("ArticleId", "Remaining");
                CREATE TABLE IF NOT EXISTS "Ratings" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Ratings" PRIMARY KEY AUTOINCREMENT,
                    "ArticleId" INTEGER NOT NULL REFERENCES "Articles" ("Id") ON DELETE CASCADE,
                    "UserId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
                    "Stars" INTEGER NOT NULL,
                    "Comment" TEXT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "UpdatedAt" TEXT NOT NULL);
                CREATE UNIQUE INDEX IF NOT EXISTS "IX_Ratings_ArticleId_UserId" ON "Ratings" ("ArticleId", "UserId");
                CREATE INDEX IF NOT EXISTS "IX_Ratings_UserId" ON "Ratings" ("UserId");
                """);
            // Vorhandener Bestand wird zur ersten Charge – mit dem bisher hinterlegten Einkaufspreis
            await ExecAsync(c, tx, """
                INSERT INTO "StockBatches" ("ArticleId", "ReceivedAt", "Quantity", "Remaining", "UnitCost", "Note", "Actor")
                SELECT "Id", strftime('%Y-%m-%d %H:%M:%S', 'now'), "Stock", "Stock", "PurchasePrice", 'Bestand bei Umstellung auf Chargen', 'System'
                FROM "Articles" a
                WHERE "Stock" > 0 AND NOT EXISTS (SELECT 1 FROM "StockBatches" b WHERE b."ArticleId" = a."Id");
                """);
        }),
        (6, "Verkaufspreis bei manuellen Verkäufen", async (c, tx) =>
        {
            await AddColumnAsync(c, tx, "StockMovements", "UnitPrice", "INTEGER NULL");
        }),
        (7, "Wunschliste mit Likes", async (c, tx) =>
        {
            await ExecAsync(c, tx, """
                CREATE TABLE IF NOT EXISTS "Wishes" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Wishes" PRIMARY KEY AUTOINCREMENT,
                    "UserId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
                    "Name" TEXT NOT NULL,
                    "Note" TEXT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "IsDone" INTEGER NOT NULL DEFAULT 0,
                    "DoneAt" TEXT NULL,
                    "DoneBy" TEXT NULL);
                CREATE INDEX IF NOT EXISTS "IX_Wishes_IsDone_CreatedAt" ON "Wishes" ("IsDone", "CreatedAt");
                CREATE INDEX IF NOT EXISTS "IX_Wishes_UserId" ON "Wishes" ("UserId");
                CREATE TABLE IF NOT EXISTS "WishLikes" (
                    "WishId" INTEGER NOT NULL REFERENCES "Wishes" ("Id") ON DELETE CASCADE,
                    "UserId" INTEGER NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
                    "CreatedAt" TEXT NOT NULL,
                    CONSTRAINT "PK_WishLikes" PRIMARY KEY ("WishId", "UserId"));
                CREATE INDEX IF NOT EXISTS "IX_WishLikes_UserId" ON "WishLikes" ("UserId");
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

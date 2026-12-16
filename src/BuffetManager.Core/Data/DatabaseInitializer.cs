using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Data;

public static class DatabaseInitializer
{
    private const string BaselineMigrationId = "20261208162712_InitialBaseline";

    public static async Task EnsureInitializedAsync(BuffetDbContext db)
    {
        bool isUpgradeWithExistingCycles = await PrepareAndMigrateAsync(db);

        // Silent DPAPI migration for legacy plaintext Gemini API keys & onboarding state for upgraded DBs
        var existingSettings = await db.AppSettings.FirstOrDefaultAsync();
        if (existingSettings != null)
        {
            bool modified = false;
            if (!string.IsNullOrWhiteSpace(existingSettings.GeminiApiKey) &&
                !SecretProtectionService.IsProtected(existingSettings.GeminiApiKey))
            {
                existingSettings.GeminiApiKey = SecretProtectionService.Protect(existingSettings.GeminiApiKey);
                modified = true;
            }
            var upgradedModel = GeminiInvoiceScannerService.UpgradeRetiredOrDefaultModel(existingSettings.GeminiModel);
            if (!string.Equals(existingSettings.GeminiModel, upgradedModel, StringComparison.Ordinal))
            {
                existingSettings.GeminiModel = upgradedModel;
                modified = true;
            }
            if (!existingSettings.IsOnboardingCompleted && isUpgradeWithExistingCycles)
            {
                existingSettings.IsOnboardingCompleted = true;
                modified = true;
            }
            if (modified)
            {
                using (db.BeginAuditSuppressedScope())
                    await db.SaveChangesAsync();
            }
        }

        // Backfill NormalizedName for existing CatalogItems so indexed lookup & alias matching work immediately
        var missingNormItems = await db.CatalogItems
            .Where(c => c.NormalizedName == "")
            .ToListAsync();
        if (missingNormItems.Count > 0)
        {
            using (db.BeginAuditSuppressedScope())
            {
                foreach (var ci in missingNormItems)
                    ci.NormalizedName = GeminiInvoiceScannerService.NormalizeArabic(ci.Name);
                await db.SaveChangesAsync();
            }
        }

        if (!await db.AppSettings.AnyAsync())
        {
            db.AppSettings.Add(new AppSettings
            {
                Id = 1,
                BuffetTitle = "حِسبة — بوفيه مركز تدريب المجندين",
                IsDarkTheme = true,
                AutoBackupEnabled = true,
                BackupRetentionCount = 14,
                IsOnboardingCompleted = false,
                WasteAlertThresholdPercent = 5m,
                GameyaDebtAlertLimit = 100_000m,
                CompletedScanImageRetentionDays = 30
            });
            await db.SaveChangesAsync();
        }

        if (!await db.Suppliers.AnyAsync())
        {
            db.Suppliers.AddRange(
                new Supplier { Name = "جمعية الأبطال 44 بوسط الدلتا", IsGameya = true, Notes = "المورد الرئيسي الآجل (الجمعية)" },
                new Supplier { Name = "مشتريات خارجية عامة", IsGameya = false, Notes = "تجار وموردون من خارج المركز (دفع فوري)" }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.ItemCategories.AnyAsync())
        {
            var teaGroup = new ItemCategory { Name = "ركن الشاي والأعشاب", IsProfitGroup = true, ColorHex = "#10B981" };
            var indomieGroup = new ItemCategory { Name = "ركن الإندومي", IsProfitGroup = true, ColorHex = "#F59E0B" };
            var snacks = new ItemCategory { Name = "سناكس وشيبسي", IsProfitGroup = false, ColorHex = "#3B82F6" };
            var drinks = new ItemCategory { Name = "عصائر ومياه غازية", IsProfitGroup = false, ColorHex = "#06B6D4" };
            var biscuits = new ItemCategory { Name = "بسكويت وكيك", IsProfitGroup = false, ColorHex = "#8B5CF6" };
            var tobacco = new ItemCategory { Name = "سجائر", IsProfitGroup = false, ColorHex = "#64748B" };
            var general = new ItemCategory { Name = "أصناف عامة ومستلزمات", IsProfitGroup = false, ColorHex = "#EC4899" };

            db.ItemCategories.AddRange(teaGroup, indomieGroup, snacks, drinks, biscuits, tobacco, general);
            await db.SaveChangesAsync();

            db.CatalogItems.AddRange(
                new CatalogItem { Name = "كرتونة شيبسي تايجر 5ج - 24ك", PricingMode = PricingMode.UnitBased, UnitsPerPack = 24, DefaultUnitSellPrice = 5m, DefaultCostPrice = 107m, DefaultSellPrice = 120m, CategoryId = snacks.Id },
                new CatalogItem { Name = "كرتونة سناكس جاجوار 5ج - 12ك", PricingMode = PricingMode.UnitBased, UnitsPerPack = 12, DefaultUnitSellPrice = 5m, DefaultCostPrice = 51m, DefaultSellPrice = 60m, CategoryId = snacks.Id },
                new CatalogItem { Name = "تايجر اكسلانس 10ج - 20ك", PricingMode = PricingMode.UnitBased, UnitsPerPack = 20, DefaultUnitSellPrice = 10m, DefaultCostPrice = 180m, DefaultSellPrice = 200m, CategoryId = snacks.Id },
                new CatalogItem { Name = "بالتة عصير أصلان 200 ملل - 27", PricingMode = PricingMode.UnitBased, UnitsPerPack = 27, DefaultUnitSellPrice = 10m, DefaultCostPrice = 180m, DefaultSellPrice = 270m, CategoryId = drinks.Id },
                new CatalogItem { Name = "بالتة ستينج 250 ملل بيبسي بلاستيك - 12", PricingMode = PricingMode.UnitBased, UnitsPerPack = 12, DefaultUnitSellPrice = 13m, DefaultCostPrice = 129m, DefaultSellPrice = 156m, CategoryId = drinks.Id },
                new CatalogItem { Name = "كوكاكولا أكشن 300 ملل - 12", PricingMode = PricingMode.UnitBased, UnitsPerPack = 12, DefaultUnitSellPrice = 13m, DefaultCostPrice = 130m, DefaultSellPrice = 156m, CategoryId = drinks.Id },
                new CatalogItem { Name = "كرتونة مياه صغيرة 0.60 لتر أكوا فينا - 20", PricingMode = PricingMode.UnitBased, UnitsPerPack = 20, DefaultUnitSellPrice = 6m, DefaultCostPrice = 107m, DefaultSellPrice = 120m, CategoryId = drinks.Id },
                new CatalogItem { Name = "بسكويت سايلو سادة وملح", PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, DefaultUnitSellPrice = 600m, DefaultCostPrice = 420m, DefaultSellPrice = 600m, CategoryId = biscuits.Id },
                new CatalogItem { Name = "بسكويت ويفر 8 علبة", PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, DefaultUnitSellPrice = 576m, DefaultCostPrice = 240m, DefaultSellPrice = 576m, CategoryId = biscuits.Id },
                new CatalogItem { Name = "كرتونة كيك إيديتا هوهوز / توينكز 8*24", PricingMode = PricingMode.UnitBased, UnitsPerPack = 192, DefaultUnitSellPrice = 6m, DefaultCostPrice = 800m, DefaultSellPrice = 1152m, CategoryId = biscuits.Id },
                new CatalogItem { Name = "سجائر كليوباترا", PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, DefaultUnitSellPrice = 60m, DefaultCostPrice = 53m, DefaultSellPrice = 60m, CategoryId = tobacco.Id },
                new CatalogItem { Name = "سجائر LM", PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, DefaultUnitSellPrice = 40m, DefaultCostPrice = 28m, DefaultSellPrice = 40m, CategoryId = tobacco.Id },
                new CatalogItem { Name = "شاي العروسة 100 فتلة", PricingMode = PricingMode.UnitBased, UnitsPerPack = 100, DefaultUnitSellPrice = 5m, DefaultCostPrice = 68m, DefaultSellPrice = 500m, CategoryId = teaGroup.Id },
                new CatalogItem { Name = "أعشاب وسط الدلتا", PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, DefaultUnitSellPrice = 240m, DefaultCostPrice = 20m, DefaultSellPrice = 240m, CategoryId = teaGroup.Id },
                new CatalogItem { Name = "كوب شاي", PricingMode = PricingMode.ConsumableZero, UnitsPerPack = 1, DefaultUnitSellPrice = 0m, DefaultCostPrice = 29.5m, DefaultSellPrice = 0m, CategoryId = teaGroup.Id },
                new CatalogItem { Name = "سكر أبيض", PricingMode = PricingMode.ConsumableZero, UnitsPerPack = 1, DefaultUnitSellPrice = 0m, DefaultCostPrice = 35m, DefaultSellPrice = 0m, CategoryId = teaGroup.Id },
                new CatalogItem { Name = "إندومي 44 كيس", PricingMode = PricingMode.UnitBased, UnitsPerPack = 44, DefaultUnitSellPrice = 11m, DefaultCostPrice = 310m, DefaultSellPrice = 484m, CategoryId = indomieGroup.Id },
                new CatalogItem { Name = "كوب للإندومي", PricingMode = PricingMode.ConsumableZero, UnitsPerPack = 1, DefaultUnitSellPrice = 0m, DefaultCostPrice = 49m, DefaultSellPrice = 0m, CategoryId = indomieGroup.Id },
                new CatalogItem { Name = "ملعقة - شوكة للإندومي", PricingMode = PricingMode.ConsumableZero, UnitsPerPack = 1, DefaultUnitSellPrice = 0m, DefaultCostPrice = 16m, DefaultSellPrice = 0m, CategoryId = indomieGroup.Id },
                new CatalogItem { Name = "عمود مناديل زينة - 12", PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, DefaultUnitSellPrice = 30m, DefaultCostPrice = 20m, DefaultSellPrice = 30m, CategoryId = general.Id }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.TrainingCycles.AnyAsync())
        {
            db.TrainingCycles.Add(new TrainingCycle
            {
                Name = $"دورة {DateTime.Today:yyyy-MM}",
                StartDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1),
                OpeningFloor = 0m,
                OpeningGameyaDebt = 0m,
                IsClosed = false,
                Notes = "الدورة الافتراضية الحالية"
            });
            await db.SaveChangesAsync();
        }
    }

    private static async Task<bool> PrepareAndMigrateAsync(BuffetDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync();

        bool hasAppSettings = await TableExistsAsync(conn, "AppSettings");
        bool hasCycles = await TableExistsAsync(conn, "TrainingCycles");
        bool hasMigrationsHistory = await TableExistsAsync(conn, "__EFMigrationsHistory");

        bool hasCycleRows = false;
        if (hasCycles)
        {
            await using var countCmd = conn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM TrainingCycles;";
            hasCycleRows = Convert.ToInt32(await countCmd.ExecuteScalarAsync()) > 0;
        }

        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        bool isUpgradingPreV150 = hasAppSettings && hasCycleRows &&
            (!hasMigrationsHistory || pending.Any(m => m.Contains("V150", StringComparison.OrdinalIgnoreCase)));

        // Create automatic pre-migration backup for existing file-backed databases
        var dataSource = conn.DataSource;
        bool isPhysicalFile = !string.IsNullOrWhiteSpace(dataSource) &&
                              !dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase) &&
                              File.Exists(dataSource) &&
                              new FileInfo(dataSource).Length > 0;

        bool needsMigration = !hasMigrationsHistory || pending.Count > 0;
        if (isPhysicalFile && hasAppSettings && needsMigration)
        {
            try
            {
                BackupService.CreateBackup(dataSource);
            }
            catch
            {
                // Do not block startup if backup folder is temporarily unavailable
            }
        }

        // Upgrade legacy v1.0 - v1.4.0 EnsureCreated databases seamlessly into EF Core Migrations
        if (hasAppSettings && !hasMigrationsHistory)
        {
            await EnsureLegacyColumnsAsync(db, conn);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL
                );
            """);
            await db.Database.ExecuteSqlRawAsync(
                $"INSERT OR IGNORE INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('{BaselineMigrationId}', '8.0.11');");

            bool hasPendingScanJobs = await TableExistsAsync(conn, "PendingScanJobs");
            bool hasWasteThreshold = await ColumnExistsAsync(conn, "AppSettings", "WasteAlertThresholdPercent");
            bool hasCatalogIsActive = await ColumnExistsAsync(conn, "CatalogItems", "IsActive");
            bool hasAuditLogs = await TableExistsAsync(conn, "AuditLogs");
            bool hasV300Aliases = await TableExistsAsync(conn, "CatalogItemAliases");
            bool hasV300AuditLines = await TableExistsAsync(conn, "InventoryAuditLines");

            foreach (var migId in db.Database.GetMigrations().Where(m => m != BaselineMigrationId))
            {
                bool alreadyApplied =
                    (migId.Contains("V150", StringComparison.OrdinalIgnoreCase) && hasPendingScanJobs && hasWasteThreshold) ||
                    (migId.Contains("V160", StringComparison.OrdinalIgnoreCase) && hasCatalogIsActive) ||
                    (migId.Contains("V200", StringComparison.OrdinalIgnoreCase) && hasAuditLogs) ||
                    (migId.Contains("V300", StringComparison.OrdinalIgnoreCase) && hasV300Aliases && hasV300AuditLines);

                if (alreadyApplied)
                {
                    await db.Database.ExecuteSqlAsync(
                        $"INSERT OR IGNORE INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ({migId}, '8.0.11');");
                }
            }
        }

        // Clean up any orphaned nullable FK references before EF Core applies strict FK constraints with PRAGMA foreign_keys=ON
        if (pending.Any(m => m.Contains("V300", StringComparison.OrdinalIgnoreCase) || m.Contains("V310", StringComparison.OrdinalIgnoreCase)))
        {
            await CleanupOrphanedForeignKeysAsync(conn);
        }

        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;");
        return isUpgradingPreV150;
    }

    private static async Task<bool> ColumnExistsAsync(System.Data.Common.DbConnection conn, string tableName, string columnName)
    {
        if (!await TableExistsAsync(conn, tableName)) return false;
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info('{tableName.Replace("'", "''")}');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task CleanupOrphanedForeignKeysAsync(System.Data.Common.DbConnection conn)
    {
        async Task TryExecAsync(string sql)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        if (await ColumnExistsAsync(conn, "ReturnLines", "CatalogItemId") && await TableExistsAsync(conn, "CatalogItems"))
            await TryExecAsync("UPDATE ReturnLines SET CatalogItemId = NULL WHERE CatalogItemId IS NOT NULL AND CatalogItemId NOT IN (SELECT Id FROM CatalogItems);");

        if (await ColumnExistsAsync(conn, "Returns", "OriginalInvoiceId") && await TableExistsAsync(conn, "Invoices"))
            await TryExecAsync("UPDATE Returns SET OriginalInvoiceId = NULL WHERE OriginalInvoiceId IS NOT NULL AND OriginalInvoiceId NOT IN (SELECT Id FROM Invoices);");

        if (await ColumnExistsAsync(conn, "PendingScanJobs", "MobileInboxItemId") && await TableExistsAsync(conn, "MobileInboxItems"))
            await TryExecAsync("UPDATE PendingScanJobs SET MobileInboxItemId = NULL WHERE MobileInboxItemId IS NOT NULL AND MobileInboxItemId NOT IN (SELECT Id FROM MobileInboxItems);");

        if (await ColumnExistsAsync(conn, "PendingScanJobs", "ResultingInvoiceId") && await TableExistsAsync(conn, "Invoices"))
            await TryExecAsync("UPDATE PendingScanJobs SET ResultingInvoiceId = NULL WHERE ResultingInvoiceId IS NOT NULL AND ResultingInvoiceId NOT IN (SELECT Id FROM Invoices);");

        if (await ColumnExistsAsync(conn, "MobileInboxItems", "ProcessedInvoiceId") && await TableExistsAsync(conn, "Invoices"))
            await TryExecAsync("UPDATE MobileInboxItems SET ProcessedInvoiceId = NULL WHERE ProcessedInvoiceId IS NOT NULL AND ProcessedInvoiceId NOT IN (SELECT Id FROM Invoices);");
    }

    private static async Task<bool> TableExistsAsync(System.Data.Common.DbConnection conn, string tableName)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{tableName.Replace("'", "''")}';";
        var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
        return count > 0;
    }

    private static async Task<bool> EnsureLegacyColumnsAsync(BuffetDbContext db, System.Data.Common.DbConnection conn)
    {
        var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info('AppSettings');";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                existingCols.Add(reader.GetString(1));
        }

        if (!existingCols.Contains("GeminiApiKey"))
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE AppSettings ADD COLUMN GeminiApiKey TEXT NULL;");
        if (!existingCols.Contains("GeminiModel"))
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE AppSettings ADD COLUMN GeminiModel TEXT NOT NULL DEFAULT '{GeminiInvoiceScannerService.DefaultModel}';");
        if (!existingCols.Contains("SecondaryBackupFolderPath"))
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE AppSettings ADD COLUMN SecondaryBackupFolderPath TEXT NULL;");
        if (!existingCols.Contains("BackupRetentionCount"))
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE AppSettings ADD COLUMN BackupRetentionCount INTEGER NOT NULL DEFAULT 14;");

        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS MobileInboxItems (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ReceivedAt TEXT NOT NULL,
                SenderLabel TEXT NOT NULL,
                SourceTypeHint INTEGER NOT NULL,
                Note TEXT NULL,
                ImagePath TEXT NULL,
                IsProcessed INTEGER NOT NULL DEFAULT 0
            );
        """);

        return existingCols.Contains("HighWasteItemThresholdPercent") && await TableExistsAsync(conn, "PendingScanJobs");
    }
}

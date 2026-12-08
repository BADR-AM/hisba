using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class BackupAndMigrationTests
{
    [Fact]
    public async Task LegacyV13Database_UpgradesToMigrations_EncryptsApiKey_WithoutDataLoss()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaUpgradeTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var dbFile = Path.Combine(tempDir, "legacy.db");

        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);

            await using (var preDb = new BuffetDbContext(opts))
            {
                await preDb.Database.EnsureCreatedAsync();
                await preDb.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS __EFMigrationsHistory;");
                preDb.AppSettings.Add(new AppSettings
                {
                    BuffetTitle = "بوفيه v1.3.0",
                    GeminiApiKey = "AIzaPlaintextLegacy999",
                    GeminiModel = "gemini-2.5-flash"
                });
                preDb.TrainingCycles.Add(new TrainingCycle
                {
                    Name = "دورة قديمة محفوظة",
                    OpeningFloor = 12345m,
                    OpeningGameyaDebt = 4000m,
                    IsClosed = false
                });
                await preDb.SaveChangesAsync();
            }

            await using (var upgradedDb = new BuffetDbContext(opts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(upgradedDb);
                var settings = await upgradedDb.AppSettings.FirstAsync();
                Assert.Equal("بوفيه v1.3.0", settings.BuffetTitle);
                Assert.True(SecretProtectionService.IsProtected(settings.GeminiApiKey));
                Assert.Equal("AIzaPlaintextLegacy999", SecretProtectionService.Unprotect(settings.GeminiApiKey));

                var cycle = await upgradedDb.TrainingCycles.FirstAsync();
                Assert.Equal("دورة قديمة محفوظة", cycle.Name);
                Assert.Equal(12345m, cycle.OpeningFloor);

                var applied = await upgradedDb.Database.GetAppliedMigrationsAsync();
                Assert.Contains("20261208162712_InitialBaseline", applied);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void BackupService_PrunesOldBackupsTo14_AndCopiesToSecondaryFolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaBackupTest_{Guid.NewGuid():N}");
        var primaryDir = Path.Combine(tempDir, "Primary");
        var secondaryDir = Path.Combine(tempDir, "Secondary");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(primaryDir);
        var fakeDb = Path.Combine(tempDir, "buffet_manager.db");

        using (var conn = new SqliteConnection($"Data Source={fakeDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE Ping (Id INTEGER PRIMARY KEY); INSERT INTO Ping (Id) VALUES (1);";
            cmd.ExecuteNonQuery();
        }

        try
        {
            for (int i = 0; i < 16; i++)
            {
                var p = Path.Combine(primaryDir, $"BuffetBackup_202601{i + 1:00}_120000_000.db");
                File.WriteAllText(p, $"old-{i}");
                File.SetCreationTimeUtc(p, DateTime.UtcNow.AddDays(-20 + i));
            }

            var created = BackupService.CreateBackup(fakeDb, primaryDir, secondaryDir, retentionCount: 14);
            Assert.True(File.Exists(created));
            Assert.Single(Directory.GetFiles(secondaryDir, "BuffetBackup_*.db"));
            Assert.Equal(14, Directory.GetFiles(primaryDir, "BuffetBackup_*.db").Length);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task OnboardingState_DefaultsFalseOnFreshDb_AndAutoTrueOnUpgradedDb()
    {
        var freshPath = Path.Combine(Path.GetTempPath(), $"HisbaFreshOnb_{Guid.NewGuid():N}.db");
        var legacyPath = Path.Combine(Path.GetTempPath(), $"HisbaLegacyOnb_{Guid.NewGuid():N}.db");

        try
        {
            var freshOpts = SqliteTestCleanup.CreateFileOptions(freshPath);
            await using (var freshDb = new BuffetDbContext(freshOpts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(freshDb);
                var s = await freshDb.AppSettings.FirstAsync();
                Assert.False(s.IsOnboardingCompleted);
            }

            var legOpts = SqliteTestCleanup.CreateFileOptions(legacyPath);
            await using (var legDb = new BuffetDbContext(legOpts))
            {
                await legDb.Database.EnsureCreatedAsync();
                await legDb.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS __EFMigrationsHistory;");
                legDb.AppSettings.Add(new AppSettings { BuffetTitle = "قديم", IsOnboardingCompleted = false });
                legDb.TrainingCycles.Add(new TrainingCycle { Name = "دورة ترقية قديمة" });
                await legDb.SaveChangesAsync();
            }

            await using (var legDb2 = new BuffetDbContext(legOpts))
            {
                await DatabaseInitializer.EnsureInitializedAsync(legDb2);
                var s2 = await legDb2.AppSettings.FirstAsync();
                Assert.True(s2.IsOnboardingCompleted);
            }
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(freshPath);
            SqliteTestCleanup.DeleteSqliteDatabase(legacyPath);
        }
    }
}

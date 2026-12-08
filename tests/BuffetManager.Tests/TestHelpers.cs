using BuffetManager.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

internal sealed class TestDbContextFactory : IDbContextFactory<BuffetDbContext>
{
    private readonly DbContextOptions<BuffetDbContext> _options;

    public TestDbContextFactory(DbContextOptions<BuffetDbContext> options)
    {
        _options = options;
    }

    public BuffetDbContext CreateDbContext() => new(_options);

    public Task<BuffetDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());
}

internal static class SqliteTestCleanup
{
    public static DbContextOptions<BuffetDbContext> CreateFileOptions(string dbFile)
    {
        var builder = new DbContextOptionsBuilder<BuffetDbContext>();
        BuffetDbContext.ConfigureSqliteOptions(builder, $"Data Source={dbFile}");
        return builder.Options;
    }

    public static void DeleteSqliteDatabase(string dbFile)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(dbFile)) File.Delete(dbFile);
        if (File.Exists(dbFile + "-wal")) File.Delete(dbFile + "-wal");
        if (File.Exists(dbFile + "-shm")) File.Delete(dbFile + "-shm");
    }
}

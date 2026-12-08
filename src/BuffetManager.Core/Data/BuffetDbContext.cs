using System.Data.Common;
using BuffetManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BuffetManager.Core.Data;

public sealed class SqliteWalInterceptor : DbConnectionInterceptor
{
    private const string ReadOnlyPragmasSql =
        "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";

    private const string ReadWritePragmasSql =
        "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";

    private static string GetPragmasForConnection(DbConnection connection)
    {
        try
        {
            var csb = new SqliteConnectionStringBuilder(connection.ConnectionString);
            if (csb.Mode == SqliteOpenMode.ReadOnly)
                return ReadOnlyPragmasSql;
        }
        catch
        {
            // Ignore malformed connection string; fall back to safe pragmas
        }

        if (string.IsNullOrWhiteSpace(connection.DataSource) ||
            connection.DataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase))
        {
            return ReadOnlyPragmasSql;
        }

        return ReadWritePragmasSql;
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        base.ConnectionOpened(connection, eventData);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = GetPragmasForConnection(connection);
        cmd.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = GetPragmasForConnection(connection);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}

public class BuffetDbContext : DbContext
{
    public BuffetDbContext(DbContextOptions<BuffetDbContext> options) : base(options) { }

    public static void ConfigureSqliteOptions(DbContextOptionsBuilder optionsBuilder, string connectionString)
    {
        optionsBuilder
            .UseSqlite(connectionString)
            .AddInterceptors(new SqliteWalInterceptor());
    }

    public static void ConfigureSqliteOptions(DbContextOptionsBuilder optionsBuilder, DbConnection connection)
    {
        optionsBuilder
            .UseSqlite(connection)
            .AddInterceptors(new SqliteWalInterceptor());
    }

    public DbSet<TrainingCycle> TrainingCycles => Set<TrainingCycle>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<ItemCategory> ItemCategories => Set<ItemCategory>();
    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<DailySettlement> DailySettlements => Set<DailySettlement>();
    public DbSet<GameyaPayment> GameyaPayments => Set<GameyaPayment>();
    public DbSet<ReturnRecord> Returns => Set<ReturnRecord>();
    public DbSet<ReturnLine> ReturnLines => Set<ReturnLine>();
    public DbSet<InventoryAudit> InventoryAudits => Set<InventoryAudit>();
    public DbSet<AppSettings> AppSettings => Set<AppSettings>();
    public DbSet<MobileInboxItem> MobileInboxItems => Set<MobileInboxItem>();
    public DbSet<PendingScanJob> PendingScanJobs => Set<PendingScanJob>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<TrainingCycle>(e =>
        {
            e.HasIndex(x => x.IsClosed);
        });

        modelBuilder.Entity<Supplier>(e =>
        {
            e.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<CatalogItem>(e =>
        {
            e.HasIndex(x => x.Name);
            e.HasOne(x => x.Category)
             .WithMany(c => c.Items)
             .HasForeignKey(x => x.CategoryId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Invoice>(e =>
        {
            e.HasIndex(x => new { x.CycleId, x.InvoiceDate });
            e.HasOne(x => x.Cycle)
             .WithMany(c => c.Invoices)
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Supplier)
             .WithMany()
             .HasForeignKey(x => x.SupplierId)
             .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InvoiceLine>(e =>
        {
            e.HasOne(x => x.Invoice)
             .WithMany(i => i.Lines)
             .HasForeignKey(x => x.InvoiceId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CatalogItem)
             .WithMany()
             .HasForeignKey(x => x.CatalogItemId)
             .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Category)
             .WithMany()
             .HasForeignKey(x => x.CategoryId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<DailySettlement>(e =>
        {
            e.HasIndex(x => new { x.CycleId, x.Date }).IsUnique();
            e.HasOne(x => x.Cycle)
             .WithMany(c => c.DailySettlements)
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GameyaPayment>(e =>
        {
            e.HasIndex(x => new { x.CycleId, x.PaymentDate });
            e.HasOne(x => x.Cycle)
             .WithMany(c => c.GameyaPayments)
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ReturnRecord>(e =>
        {
            e.HasIndex(x => new { x.CycleId, x.ReturnDate });
            e.HasOne(x => x.Cycle)
             .WithMany(c => c.Returns)
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Supplier)
             .WithMany()
             .HasForeignKey(x => x.SupplierId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ReturnLine>(e =>
        {
            e.HasOne(x => x.ReturnRecord)
             .WithMany(r => r.Lines)
             .HasForeignKey(x => x.ReturnRecordId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InventoryAudit>(e =>
        {
            e.HasOne(x => x.Cycle)
             .WithMany(c => c.InventoryAudits)
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PendingScanJob>(e =>
        {
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.CreatedAtUtc);
        });
    }
}

public class BuffetDbContextFactory : IDesignTimeDbContextFactory<BuffetDbContext>
{
    public BuffetDbContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<BuffetDbContext>();
        BuffetDbContext.ConfigureSqliteOptions(builder, "Data Source=design_time_hisba.db");
        return new BuffetDbContext(builder.Options);
    }
}

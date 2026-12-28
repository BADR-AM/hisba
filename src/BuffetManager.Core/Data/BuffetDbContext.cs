using System.Data.Common;
using System.Text.Encodings.Web;
using System.Text.Json;
using BuffetManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BuffetManager.Core.Data;

public sealed class SqliteWalInterceptor : DbConnectionInterceptor
{
    private const string ReadOnlyPragmasSql =
        "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";

    private const string ReadWritePragmasSql =
        "PRAGMA busy_timeout=5000; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";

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
    public DbSet<CatalogItemAlias> CatalogItemAliases => Set<CatalogItemAlias>();
    public DbSet<CatalogPriceHistory> CatalogPriceHistories => Set<CatalogPriceHistory>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<DailySettlement> DailySettlements => Set<DailySettlement>();
    public DbSet<GameyaPayment> GameyaPayments => Set<GameyaPayment>();
    public DbSet<ReturnRecord> Returns => Set<ReturnRecord>();
    public DbSet<ReturnLine> ReturnLines => Set<ReturnLine>();
    public DbSet<InventoryAudit> InventoryAudits => Set<InventoryAudit>();
    public DbSet<InventoryAuditLine> InventoryAuditLines => Set<InventoryAuditLine>();
    public DbSet<AppSettings> AppSettings => Set<AppSettings>();
    public DbSet<MobileInboxItem> MobileInboxItems => Set<MobileInboxItem>();
    public DbSet<PendingScanJob> PendingScanJobs => Set<PendingScanJob>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    private readonly AsyncLocal<int> _auditSuppressDepth = new();
    private bool _isWritingAuditLogs;
    private readonly AsyncLocal<string?> _auditActorOverride = new();
    private string _defaultAuditActor = "الضابط المسؤول";

    public string CurrentAuditActor
    {
        get => _auditActorOverride.Value ?? _defaultAuditActor;
        set => _defaultAuditActor = string.IsNullOrWhiteSpace(value) ? "الضابط المسؤول" : value.Trim();
    }

    public IDisposable BeginAuditActorScope(string actor)
    {
        var previous = _auditActorOverride.Value;
        _auditActorOverride.Value = string.IsNullOrWhiteSpace(actor) ? _defaultAuditActor : actor.Trim();
        return new AuditScope(() => _auditActorOverride.Value = previous);
    }

    public IDisposable BeginAuditSuppressedScope()
    {
        var previous = _auditSuppressDepth.Value;
        _auditSuppressDepth.Value = previous + 1;
        return new AuditScope(() => _auditSuppressDepth.Value = previous);
    }

    private sealed class AuditScope(Action onDispose) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            onDispose();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<AppSettings>(e =>
        {
            e.Property(x => x.EnableLocalSyncServer).HasDefaultValue(true);
            e.Property(x => x.ArchivedAttachmentsRetentionDays).HasDefaultValue(180);
        });

        modelBuilder.Entity<TrainingCycle>(e =>
        {
            e.HasIndex(x => x.IsClosed)
             .IsUnique()
             .HasFilter("[IsClosed] = 0");
        });

        modelBuilder.Entity<Supplier>(e =>
        {
            e.HasIndex(x => x.Name);
        });

        modelBuilder.Entity<CatalogItem>(e =>
        {
            e.HasIndex(x => x.Name);
            e.HasIndex(x => x.NormalizedName);
            e.HasIndex(x => x.Barcode)
             .IsUnique()
             .HasFilter("[Barcode] IS NOT NULL AND [Barcode] <> ''");
            e.HasOne(x => x.Category)
             .WithMany(c => c.Items)
             .HasForeignKey(x => x.CategoryId)
             .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.PreferredSupplier)
             .WithMany()
             .HasForeignKey(x => x.SupplierId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CatalogItemAlias>(e =>
        {
            e.HasIndex(x => x.NormalizedAlias);
            e.HasIndex(x => new { x.CatalogItemId, x.NormalizedAlias }).IsUnique();
            e.HasOne(x => x.CatalogItem)
             .WithMany()
             .HasForeignKey(x => x.CatalogItemId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CatalogPriceHistory>(e =>
        {
            e.HasIndex(x => new { x.CatalogItemId, x.RecordedAt });
            e.HasOne(x => x.CatalogItem)
             .WithMany()
             .HasForeignKey(x => x.CatalogItemId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Invoice)
             .WithMany()
             .HasForeignKey(x => x.InvoiceId)
             .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Supplier)
             .WithMany()
             .HasForeignKey(x => x.SupplierId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Invoice>(e =>
        {
            e.HasIndex(x => new { x.CycleId, x.InvoiceDate });
            e.HasIndex(x => x.StatementNumber);
            e.HasIndex(x => x.ReceiptNumber);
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
            e.HasIndex(x => x.OriginalInvoiceId);
            e.HasOne(x => x.Cycle)
             .WithMany(c => c.Returns)
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Supplier)
             .WithMany()
             .HasForeignKey(x => x.SupplierId)
             .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.OriginalInvoice)
             .WithMany()
             .HasForeignKey(x => x.OriginalInvoiceId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ReturnLine>(e =>
        {
            e.HasIndex(x => x.CatalogItemId);
            e.HasOne(x => x.ReturnRecord)
             .WithMany(r => r.Lines)
             .HasForeignKey(x => x.ReturnRecordId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CatalogItem)
             .WithMany()
             .HasForeignKey(x => x.CatalogItemId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<InventoryAudit>(e =>
        {
            e.HasOne(x => x.Cycle)
             .WithMany(c => c.InventoryAudits)
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InventoryAuditLine>(e =>
        {
            e.HasIndex(x => x.CatalogItemId);
            e.HasOne(x => x.InventoryAudit)
             .WithMany(a => a.Lines)
             .HasForeignKey(x => x.InventoryAuditId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CatalogItem)
             .WithMany()
             .HasForeignKey(x => x.CatalogItemId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MobileInboxItem>(e =>
        {
            e.HasIndex(x => x.IsProcessed);
            e.HasOne(x => x.Cycle)
             .WithMany()
             .HasForeignKey(x => x.CycleId)
             .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ProcessedInvoice)
             .WithMany()
             .HasForeignKey(x => x.ProcessedInvoiceId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PendingScanJob>(e =>
        {
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.CreatedAtUtc);
            e.HasOne(x => x.MobileInboxItem)
             .WithMany()
             .HasForeignKey(x => x.MobileInboxItemId)
             .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.ResultingInvoice)
             .WithMany()
             .HasForeignKey(x => x.ResultingInvoiceId)
             .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AuditLog>(e =>
        {
            e.HasIndex(x => x.TimestampUtc);
            e.HasIndex(x => x.EntityType);
            e.HasIndex(x => new { x.EntityType, x.EntityId });
            e.HasIndex(x => x.CycleId);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceAuditImmutability();
        var pending = CapturePendingAuditEntries();
        if (pending.Count == 0 || Database.CurrentTransaction != null || !Database.IsRelational())
        {
            var res = base.SaveChanges(acceptAllChangesOnSuccess);
            if (pending.Count > 0)
                PersistAuditEntries(pending, acceptAllChangesOnSuccess);
            return res;
        }

        using var tx = Database.BeginTransaction();
        var result = base.SaveChanges(acceptAllChangesOnSuccess);
        PersistAuditEntries(pending, acceptAllChangesOnSuccess);
        tx.Commit();
        return result;
    }

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        EnforceAuditImmutability();
        var pending = CapturePendingAuditEntries();
        if (pending.Count == 0 || Database.CurrentTransaction != null || !Database.IsRelational())
        {
            var res = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (pending.Count > 0)
                await PersistAuditEntriesAsync(pending, acceptAllChangesOnSuccess, cancellationToken);
            return res;
        }

        await using var tx = await Database.BeginTransactionAsync(cancellationToken);
        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        await PersistAuditEntriesAsync(pending, acceptAllChangesOnSuccess, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return result;
    }

    private void EnforceAuditImmutability()
    {
        foreach (var entry in ChangeTracker.Entries<AuditLog>())
        {
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("سجل التدقيق المالي غير قابل للتعديل أو الحذف (Append-Only).");
        }
    }

    private static readonly HashSet<Type> AuditedEntityTypes =
    [
        typeof(TrainingCycle),
        typeof(Invoice),
        typeof(DailySettlement),
        typeof(GameyaPayment),
        typeof(ReturnRecord),
        typeof(InventoryAudit),
        typeof(CatalogItem),
        typeof(ItemCategory),
        typeof(Supplier),
        typeof(AppSettings)
    ];

    private static readonly HashSet<string> SecretPropertyNames =
        new(StringComparer.Ordinal) { "PasswordHash", "PasswordSalt", "GeminiApiKey" };

    private static readonly JsonSerializerOptions AuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private sealed class PendingAuditSnapshot
    {
        public EntityEntry Entry { get; init; } = null!;
        public AuditLog Log { get; init; } = null!;
    }

    private List<PendingAuditSnapshot> CapturePendingAuditEntries()
    {
        if (_isWritingAuditLogs || _auditSuppressDepth.Value > 0)
            return [];

        var dirtyInvoiceLineParents = ChangeTracker.Entries<InvoiceLine>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => e.Entity.InvoiceId)
            .Where(id => id > 0)
            .ToHashSet();
        var dirtyReturnLineParents = ChangeTracker.Entries<ReturnLine>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => e.Entity.ReturnRecordId)
            .Where(id => id > 0)
            .ToHashSet();

        var list = new List<PendingAuditSnapshot>();
        foreach (var entry in ChangeTracker.Entries())
        {
            bool parentHasDirtyLines =
                (entry.Entity is Invoice inv && inv.Id > 0 && dirtyInvoiceLineParents.Contains(inv.Id)) ||
                (entry.Entity is ReturnRecord ret && ret.Id > 0 && dirtyReturnLineParents.Contains(ret.Id));

            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted) && !parentHasDirtyLines)
                continue;
            if (!AuditedEntityTypes.Contains(entry.Entity.GetType()))
                continue;

            var action = (entry.State == EntityState.Unchanged && parentHasDirtyLines)
                ? AuditActionType.Update
                : entry.State switch
                {
                    EntityState.Added => AuditActionType.Create,
                    EntityState.Modified => AuditActionType.Update,
                    EntityState.Deleted => AuditActionType.Delete,
                    _ => AuditActionType.Update
                };

            string? oldJson = null;
            string? newJson = null;

            if (entry.State is EntityState.Modified or EntityState.Deleted)
                oldJson = SerializeProperties(entry, useOriginal: true, onlyModified: entry.State == EntityState.Modified);

            if (entry.State is EntityState.Added or EntityState.Modified)
                newJson = SerializeProperties(entry, useOriginal: false, onlyModified: entry.State == EntityState.Modified);

            if (parentHasDirtyLines && (newJson is null or "{}"))
            {
                if (entry.Entity is Invoice dirtyInv)
                    newJson = JsonSerializer.Serialize(new { LinesModifiedCount = dirtyInv.Lines.Count, TotalCost = dirtyInv.TotalCost, TotalSellValue = dirtyInv.TotalSellValue }, AuditJsonOptions);
                else if (entry.Entity is ReturnRecord dirtyRet)
                    newJson = JsonSerializer.Serialize(new { LinesModifiedCount = dirtyRet.Lines.Count, dirtyRet.TotalCostReturned, dirtyRet.TotalSellReturned }, AuditJsonOptions);
            }

            if (entry.State == EntityState.Modified && oldJson == "{}" && newJson == "{}")
                continue;

            list.Add(new PendingAuditSnapshot
            {
                Entry = entry,
                Log = new AuditLog
                {
                    TimestampUtc = DateTime.UtcNow,
                    ActionType = action,
                    EntityType = entry.Entity.GetType().Name,
                    EntityId = TryGetEntityId(entry),
                    CycleId = TryGetCycleId(entry),
                    Actor = string.IsNullOrWhiteSpace(CurrentAuditActor) ? "الضابط المسؤول" : CurrentAuditActor,
                    Summary = BuildAuditSummary(action, entry.Entity),
                    OldValuesJson = oldJson,
                    NewValuesJson = newJson
                }
            });
        }
        return list;
    }

    private void PersistAuditEntries(List<PendingAuditSnapshot> pending, bool acceptAllChangesOnSuccess)
    {
        _isWritingAuditLogs = true;
        try
        {
            foreach (var item in pending)
            {
                item.Log.EntityId ??= TryGetEntityId(item.Entry);
                item.Log.CycleId ??= TryGetCycleId(item.Entry);
                AuditLogs.Add(item.Log);
            }
            base.SaveChanges(acceptAllChangesOnSuccess);
        }
        finally
        {
            _isWritingAuditLogs = false;
        }
    }

    private async Task PersistAuditEntriesAsync(List<PendingAuditSnapshot> pending, bool acceptAllChangesOnSuccess, CancellationToken ct)
    {
        _isWritingAuditLogs = true;
        try
        {
            foreach (var item in pending)
            {
                item.Log.EntityId ??= TryGetEntityId(item.Entry);
                item.Log.CycleId ??= TryGetCycleId(item.Entry);
                AuditLogs.Add(item.Log);
            }
            await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
        }
        finally
        {
            _isWritingAuditLogs = false;
        }
    }

    private static string SerializeProperties(EntityEntry entry, bool useOriginal, bool onlyModified)
    {
        var dict = new Dictionary<string, object?>();
        foreach (var prop in entry.Properties)
        {
            if (onlyModified && !prop.IsModified)
                continue;

            var name = prop.Metadata.Name;
            var val = useOriginal ? prop.OriginalValue : prop.CurrentValue;
            if (SecretPropertyNames.Contains(name))
            {
                dict[name] = val == null ? null : "***";
            }
            else if (val is string str && str.Length > 300)
            {
                dict[name] = str[..300] + "...";
            }
            else
            {
                dict[name] = val;
            }
        }
        return JsonSerializer.Serialize(dict, AuditJsonOptions);
    }

    private static int? TryGetEntityId(EntityEntry entry)
    {
        var idProp = entry.Properties.FirstOrDefault(p => p.Metadata.Name == "Id");
        if (idProp?.CurrentValue is int idVal && idVal > 0)
            return idVal;
        return null;
    }

    private static int? TryGetCycleId(EntityEntry entry)
    {
        if (entry.Entity is TrainingCycle tc && tc.Id > 0)
            return tc.Id;
        var cycleProp = entry.Properties.FirstOrDefault(p => p.Metadata.Name == "CycleId");
        return cycleProp?.CurrentValue as int?;
    }

    private static string BuildAuditSummary(AuditActionType action, object entity)
    {
        var verb = action switch
        {
            AuditActionType.Create => "إضافة",
            AuditActionType.Update => "تعديل",
            AuditActionType.Delete => "حذف",
            _ => "عملية على"
        };

        return entity switch
        {
            Invoice inv => $"{verb} فاتورة {(inv.SourceType == InvoiceSourceType.Gameya ? "جمعية" : inv.SourceType == InvoiceSourceType.ExternalGoods ? "خارجية بضاعة" : "مصروف تشغيلي")} بتاريخ {inv.InvoiceDate:yyyy-MM-dd} (تكلفة {inv.TotalCost:N2} / بيع {inv.TotalSellValue:N2})",
            DailySettlement s => $"{verb} تسوية يوم {s.Date:yyyy-MM-dd} (تنزيل أرضية {s.FloorSalesDeducted:N2} ج.م)",
            GameyaPayment p => $"{verb} دفعة سداد للجمعية بمبلغ {p.Amount:N2} ج.م بتاريخ {p.PaymentDate:yyyy-MM-dd}",
            ReturnRecord r => $"{verb} {(r.SourceType == ReturnSourceType.WasteOrDamage ? "هالك وتالف" : "مرتجع")} بقيمة بيع {r.TotalSellReturned:N2} ج.م — {r.Description}",
            InventoryAudit a => $"{verb} {(a.IsDraft ? "مسودة جرد" : "جرد فعلي")} بمبلغ {a.ActualFloor:N2} ج.م (فرق {a.Variance:N2})",
            TrainingCycle c => $"{verb} دورة تدريبية: {c.Name} (افتتاحي {c.OpeningFloor:N2})",
            CatalogItem ci => $"{verb} صنف كتالوج: {ci.Name}",
            ItemCategory cat => $"{verb} تصنيف: {cat.Name}",
            Supplier sup => $"{verb} مورد: {sup.Name}",
            Models.AppSettings => $"{verb} إعدادات النظام والأمان",
            _ => $"{verb} {entity.GetType().Name}"
        };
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

using BuffetManager.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Core.Data;

public class BuffetDbContext : DbContext
{
    public BuffetDbContext(DbContextOptions<BuffetDbContext> options) : base(options) { }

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
    }
}

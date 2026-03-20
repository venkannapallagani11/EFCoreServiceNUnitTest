using EfCoreSpike.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSpike.Api.Data;

/// <summary>
/// EF Core DbContext used directly by the service layer — no repository abstraction.
/// Configured for large datasets: split queries, indexes on query columns, soft-delete filter.
/// </summary>
public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options) { }

    // virtual — allows Moq to override for interaction-verification tests
    public virtual DbSet<Product> Products { get; set; } = null!;
    public virtual DbSet<Order> Orders { get; set; } = null!;

    // NOTE: UseQuerySplittingBehavior is a relational-provider extension.
    // It must be chained onto UseSqlite() / UseSqlServer() in Program.cs,
    // NOT called here on the base DbContextOptionsBuilder — that causes:
    //   "does not contain a definition for UseQuerySplittingBehavior"
    // See Program.cs for the correct registration.

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).ValueGeneratedOnAdd();

            // String columns
            entity.Property(p => p.Name).HasMaxLength(200).IsRequired();
            entity.Property(p => p.Sku).HasMaxLength(50).IsRequired();
            entity.Property(p => p.Category).HasMaxLength(100).IsRequired();
            entity.Property(p => p.SubCategory).HasMaxLength(100).IsRequired();
            entity.Property(p => p.SupplierCode).HasMaxLength(20).IsRequired();
            entity.Property(p => p.CurrencyCode).HasMaxLength(3).IsRequired();
            entity.Property(p => p.UnitOfMeasure).HasMaxLength(20).IsRequired();

            // Decimal precision
            entity.Property(p => p.Price).HasPrecision(18, 2);
            entity.Property(p => p.CostPrice).HasPrecision(18, 2);
            entity.Property(p => p.WholesalePrice).HasPrecision(18, 2);
            entity.Property(p => p.RrpPrice).HasPrecision(18, 2);
            entity.Property(p => p.TaxRate).HasPrecision(5, 4);
            entity.Property(p => p.DiscountPct).HasPrecision(5, 2);
            entity.Property(p => p.WeightKg).HasPrecision(10, 3);

            // Unique constraints — business keys
            entity.HasIndex(p => p.Sku).IsUnique();
            entity.HasIndex(p => p.Name).IsUnique();

            // ---- Performance indexes for common WHERE / ORDER BY columns ----
            // Single-column indexes for frequent individual filters
            entity.HasIndex(p => p.IsActive);
            entity.HasIndex(p => p.Category);
            entity.HasIndex(p => p.SupplierId);
            entity.HasIndex(p => p.CreatedAt);
            entity.HasIndex(p => p.IsDeleted);

            // Composite indexes for the most common multi-column predicates
            entity.HasIndex(p => new { p.IsActive, p.Category });
            entity.HasIndex(p => new { p.IsActive, p.IsFeatured });
            entity.HasIndex(p => new { p.IsDeleted, p.DeletedAt });

            // Global query filter — IsDeleted rows are excluded from all queries.
            // Use .IgnoreQueryFilters() to include them (e.g. purge job).
            entity.HasQueryFilter(p => !p.IsDeleted);
        });

        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.Id).ValueGeneratedOnAdd();
            entity.HasMany(o => o.Items)
                  .WithOne()
                  .HasForeignKey(i => i.OrderId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.HasKey(i => i.Id);
            entity.Property(i => i.Id).ValueGeneratedOnAdd();
        });
    }
}

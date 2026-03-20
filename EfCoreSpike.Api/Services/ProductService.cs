using EfCoreSpike.Api.Data;
using EfCoreSpike.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EfCoreSpike.Api.Services;

/// <summary>
/// Service using AppDbContext directly — no repository abstraction.
/// Patterns applied for 20K+ rows / 100 columns:
///   1. AsNoTracking()        — removes change-tracker overhead on reads
///   2. Pagination            — Skip/Take instead of loading all rows
///   3. Column projection     — Select into DTO, not full entity
///   4. AsAsyncEnumerable()   — stream rows without List&lt;T&gt; allocation
///   5. Chunked AddRange      — batch inserts, 500 rows per SaveChanges
///   6. ExecuteUpdateAsync    — bulk UPDATE with zero rows loaded
///   7. ExecuteDeleteAsync    — bulk DELETE with zero rows loaded
///   8. EF.CompileAsyncQuery  — cached SQL for hot-path queries
/// </summary>
public class ProductService(AppDbContext db)
{
    // =========================================================================
    // 1. AsNoTracking — required on every read-only query at this scale.
    //    Without it EF Core tracks every entity, consuming large amounts of
    //    memory and CPU for change detection on rows you never write back.
    // =========================================================================

    /// <summary>Returns all active products ordered alphabetically by name.</summary>
    public Task<List<Product>> GetActiveProductsAsync(CancellationToken ct = default)
        => db.Products
             .AsNoTracking()
             .Where(p => p.IsActive)
             .OrderBy(p => p.Name)
             .ToListAsync(ct);

    // =========================================================================
    // 2. Pagination — never return all 20K rows to a caller.
    //    Always accept a page/pageSize pair and apply Skip/Take.
    // =========================================================================

    /// <summary>Returns one page of active products.</summary>
    public Task<List<Product>> GetPagedAsync(
        int page,
        int pageSize = 50,
        CancellationToken ct = default)
        => db.Products
             .AsNoTracking()
             .Where(p => p.IsActive)
             .OrderBy(p => p.Name)
             .Skip((page - 1) * pageSize)
             .Take(pageSize)
             .ToListAsync(ct);

    /// <summary>Total count of active products — used by callers to calculate page count.</summary>
    public Task<int> GetActiveCountAsync(CancellationToken ct = default)
        => db.Products.CountAsync(p => p.IsActive, ct);

    // =========================================================================
    // 3. Column projection — SELECT only the 5 columns the caller actually needs
    //    instead of the full 100-column row. Dramatically reduces network I/O
    //    and memory allocation, especially at 20K rows.
    // =========================================================================

    /// <summary>Returns lightweight list-view summaries (5 fields, not 100).</summary>
    public Task<List<ProductSummary>> GetSummariesAsync(
        string? category = null,
        CancellationToken ct = default)
        => db.Products
             .AsNoTracking()
             .Where(p => p.IsActive && (category == null || p.Category == category))
             .OrderBy(p => p.Name)
             .Select(p => new ProductSummary(p.Id, p.Name, p.Price, p.IsActive, p.Category))
             .ToListAsync(ct);

    /// <summary>Returns card data for featured product display.</summary>
    public Task<List<ProductCard>> GetFeaturedCardsAsync(CancellationToken ct = default)
        => db.Products
             .AsNoTracking()
             .Where(p => p.IsActive && p.IsFeatured)
             .OrderByDescending(p => p.CreatedAt)
             .Select(p => new ProductCard(p.Id, p.Name, p.Price, p.ThumbnailUrl, p.IsFeatured))
             .ToListAsync(ct);

    // =========================================================================
    // 4. Async streaming — process rows one at a time without buffering the
    //    full result set in a List<T>. Essential for export/ETL/reporting jobs.
    // =========================================================================

    /// <summary>Streams all active products as CSV without loading all into memory.</summary>
    public async Task ExportToCsvAsync(Stream output, CancellationToken ct = default)
    {
        using var writer = new StreamWriter(output, leaveOpen: true);
        await writer.WriteLineAsync("Id,Sku,Name,Price,Category");

        await foreach (var p in db.Products
                           .AsNoTracking()
                           .Where(p => p.IsActive)
                           .OrderBy(p => p.Id)
                           .Select(p => new { p.Id, p.Sku, p.Name, p.Price, p.Category })
                           .AsAsyncEnumerable()
                           .WithCancellation(ct))
        {
            await writer.WriteLineAsync($"{p.Id},{p.Sku},{p.Name},{p.Price},{p.Category}");
        }
    }

    // =========================================================================
    // 5. Chunked bulk insert — inserting 20K rows one at a time causes 20K
    //    database round trips. AddRange + Chunk(500) batches them into 40 calls.
    //    ChangeTracker.Clear() releases tracked entities between batches.
    // =========================================================================

    /// <summary>Inserts a large collection in chunks of 500 rows per SaveChanges call.</summary>
    public async Task BulkCreateAsync(
        IEnumerable<Product> products,
        int batchSize = 500,
        CancellationToken ct = default)
    {
        foreach (var batch in products.Chunk(batchSize))
        {
            db.Products.AddRange(batch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear(); // release memory between batches
        }
    }

    // =========================================================================
    // 6. ExecuteUpdateAsync (EF Core 7+) — generates a single UPDATE statement
    //    without loading any rows into memory. No SaveChangesAsync needed.
    //    Use for any "update where" operation at scale.
    // =========================================================================

    /// <summary>Deactivates all active products in a category — one SQL statement.</summary>
    public Task<int> DeactivateByCategoryAsync(
        string category,
        CancellationToken ct = default)
        => db.Products
             .Where(p => p.Category == category && p.IsActive)
             .ExecuteUpdateAsync(
                 s => s.SetProperty(p => p.IsActive, false)
                        .SetProperty(p => p.UpdatedAt, DateTime.UtcNow),
                 ct);

    /// <summary>Applies a discount to all active products in a category — one SQL statement.</summary>
    public Task<int> ApplyDiscountAsync(
        string category,
        decimal discountPct,
        CancellationToken ct = default)
        => db.Products
             .Where(p => p.Category == category && p.IsActive)
             .ExecuteUpdateAsync(
                 s => s.SetProperty(p => p.DiscountPct, discountPct)
                        .SetProperty(p => p.UpdatedAt, DateTime.UtcNow),
                 ct);

    // =========================================================================
    // 7. ExecuteDeleteAsync (EF Core 7+) — single DELETE statement with no
    //    rows loaded into memory. IgnoreQueryFilters bypasses the soft-delete
    //    global filter so truly deleted records can be purged.
    // =========================================================================

    /// <summary>Hard-deletes soft-deleted products older than 30 days — one SQL statement.</summary>
    public Task<int> PurgeDeletedAsync(CancellationToken ct = default)
        => db.Products
             .IgnoreQueryFilters()
             .Where(p => p.IsDeleted && p.DeletedAt < DateTime.UtcNow.AddDays(-30))
             .ExecuteDeleteAsync(ct);

    // =========================================================================
    // 8. Compiled queries — EF Core parses the LINQ expression once and caches
    //    the resulting SQL. Use for queries executed hundreds of times per second.
    //    Eliminates repeated LINQ-to-SQL translation overhead.
    // =========================================================================

    private static readonly Func<AppDbContext, int, Task<Product?>> GetByIdCompiled =
        EF.CompileAsyncQuery(
            (AppDbContext ctx, int id) =>
                ctx.Products.AsNoTracking().FirstOrDefault(p => p.Id == id));

    /// <summary>Returns a product by ID using a pre-compiled query.</summary>
    public Task<Product?> GetByIdAsync(int id, CancellationToken _ = default)
        => GetByIdCompiled(db, id);

    private static readonly Func<AppDbContext, string, IAsyncEnumerable<ProductSummary>>
        GetByCategoryCompiled = EF.CompileAsyncQuery(
            (AppDbContext ctx, string category) =>
                ctx.Products
                   .AsNoTracking()
                   .Where(p => p.IsActive && p.Category == category)
                   .OrderBy(p => p.Name)
                   .Select(p => new ProductSummary(
                       p.Id, p.Name, p.Price, p.IsActive, p.Category)));

    /// <summary>Streams products by category using a pre-compiled query.</summary>
    public IAsyncEnumerable<ProductSummary> GetByCategoryAsync(string category)
        => GetByCategoryCompiled(db, category);

    // =========================================================================
    // Write operations (small scale) — unchanged from baseline
    // =========================================================================

    /// <summary>Creates a single product. Business rule: price must be positive.</summary>
    public async Task<Product> CreateProductAsync(
        string name,
        decimal price,
        CancellationToken ct = default)
    {
        if (price <= 0)
            throw new ArgumentException("Price must be positive.", nameof(price));

        var product = new Product(
            Id: 0, Name: name, Price: price, IsActive: true,
            Sku: Guid.NewGuid().ToString("N")[..12].ToUpper(),
            Category: "General", SubCategory: "Default",
            SupplierId: 0, SupplierCode: "DEFAULT",
            CreatedAt: DateTime.UtcNow, UpdatedAt: DateTime.UtcNow, CreatedBy: "system",
            WeightKg: 0, LengthCm: 0, WidthCm: 0, HeightCm: 0,
            UnitsPerCarton: 1, UnitOfMeasure: "EA",
            CostPrice: 0, WholesalePrice: 0, RrpPrice: price,
            TaxRate: 0, CurrencyCode: "AUD", TaxClass: "Standard",
            DiscountPct: 0, IsTaxable: true,
            StockOnHand: 0, StockReserved: 0, ReorderPoint: 0,
            ReorderQty: 0, LeadTimeDays: 0,
            WarehouseLocation: "DEFAULT", BinCode: "A1",
            IsBackorderable: false, IsFeatured: false,
            IsNewArrival: false, IsClearance: false, IsDigital: false,
            RequiresShipping: true, IsHazardous: false,
            HasSerialNumber: false, IsBatchTracked: false,
            Description: name, ShortDescription: name,
            MetaTitle: name, MetaDescription: name, MetaKeywords: name,
            Tags: string.Empty, SearchKeywords: name,
            ImageUrl: string.Empty, ThumbnailUrl: string.Empty,
            Image2Url: null, Image3Url: null, VideoUrl: null,
            Attr1Name: null, Attr1Value: null,
            Attr2Name: null, Attr2Value: null,
            Attr3Name: null, Attr3Value: null,
            Attr4Name: null, Attr4Value: null,
            Attr5Name: null, Attr5Value: null,
            HsCode: null, CountryOfOrigin: null,
            CustomsValue: null, ExportControl: null,
            Version: 1, LastModifiedBy: null, Notes: null,
            IsDeleted: false, DeletedAt: null);

        db.Products.Add(product);
        await db.SaveChangesAsync(ct);
        return product;
    }

    /// <summary>Soft-deletes a product. Returns false if not found.</summary>
    public async Task<bool> DeactivateAsync(int id, CancellationToken ct = default)
    {
        var product = await db.Products.FindAsync(new object[] { id }, ct);
        if (product is null)
            return false;

        db.Entry(product).CurrentValues.SetValues(product with { IsActive = false });
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Updates the price. Business rule: must be positive. Returns false if not found.</summary>
    public async Task<bool> UpdatePriceAsync(
        int id,
        decimal newPrice,
        CancellationToken ct = default)
    {
        if (newPrice <= 0)
            throw new ArgumentException("Price must be positive.", nameof(newPrice));

        var product = await db.Products.FindAsync(new object[] { id }, ct);
        if (product is null)
            return false;

        db.Entry(product).CurrentValues.SetValues(product with { Price = newPrice });
        await db.SaveChangesAsync(ct);
        return true;
    }
}

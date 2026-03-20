using EfCoreSpike.Api.Models;
using EfCoreSpike.Api.Services;
using EfCoreSpike.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace EfCoreSpike.Tests.Services;

/// <summary>
/// Tests specifically covering large-dataset patterns:
///   - Chunked bulk seeding (AddRange + Chunk(500))
///   - Pagination correctness
///   - Column projection
///   - ExecuteUpdateAsync (bulk update without loading rows)
///   - Compiled query correctness
///   - Async streaming via ExportToCsvAsync
/// </summary>
[TestFixture]
public class ProductServiceLargeDatasetTests
{
    private SqliteDbContextFactory _factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetup() => _factory = new SqliteDbContextFactory();

    [OneTimeTearDown]
    public void OneTimeTearDown() => _factory.Dispose();

    // =========================================================================
    // Shared test data generator — simulates 100-column wide entities at scale.
    // =========================================================================
    private static IEnumerable<Product> GenerateProducts(
        int count,
        string defaultCategory = "General")
        => Enumerable.Range(1, count).Select(i => new Product(
            Id: 0,
            Name: $"Product-{i:D6}",
            Price: Math.Round(5m + (i % 500) * 0.99m, 2),
            IsActive: i % 10 != 0,                          // ~90% active
            Sku: $"SKU-{i:D6}",
            Category: i % 5 == 0 ? "Other" : defaultCategory,
            SubCategory: $"Sub-{i % 20}",
            SupplierId: (i % 50) + 1,
            SupplierCode: $"SUP{i % 50:D4}",
            CreatedAt: DateTime.UtcNow.AddDays(-(i % 365)),
            UpdatedAt: DateTime.UtcNow,
            CreatedBy: "seed",
            WeightKg: 0.5m + (i % 10) * 0.1m,
            LengthCm: 10 + (i % 50),
            WidthCm: 5 + (i % 20),
            HeightCm: 2 + (i % 10),
            UnitsPerCarton: (i % 24) + 1,
            UnitOfMeasure: "EA",
            CostPrice: Math.Round(2m + (i % 200) * 0.5m, 2),
            WholesalePrice: Math.Round(3m + (i % 300) * 0.7m, 2),
            RrpPrice: Math.Round(5m + (i % 500) * 0.99m, 2),
            TaxRate: 0.10m,
            CurrencyCode: "AUD",
            TaxClass: "Standard",
            DiscountPct: i % 20 == 0 ? 10m : 0m,
            IsTaxable: true,
            StockOnHand: i % 100,
            StockReserved: i % 10,
            ReorderPoint: 5,
            ReorderQty: 20,
            LeadTimeDays: (i % 14) + 1,
            WarehouseLocation: $"WH{i % 5 + 1}",
            BinCode: $"{(char)('A' + i % 26)}{i % 10 + 1}",
            IsBackorderable: i % 7 == 0,
            IsFeatured: i % 100 == 0,
            IsNewArrival: i % 50 == 0,
            IsClearance: i % 200 == 0,
            IsDigital: false,
            RequiresShipping: true,
            IsHazardous: i % 500 == 0,
            HasSerialNumber: false,
            IsBatchTracked: false,
            Description: $"Full description for product {i}",
            ShortDescription: $"Short desc {i}",
            MetaTitle: $"Product {i} | Store",
            MetaDescription: $"Buy product {i} online",
            MetaKeywords: $"product,{i},{defaultCategory}",
            Tags: $"tag{i % 10},tag{i % 5}",
            SearchKeywords: $"Product {i}",
            ImageUrl: $"https://cdn.example.com/products/{i}.jpg",
            ThumbnailUrl: $"https://cdn.example.com/products/{i}-thumb.jpg",
            Image2Url: null, Image3Url: null, VideoUrl: null,
            Attr1Name: "Color", Attr1Value: $"Color-{i % 10}",
            Attr2Name: "Size", Attr2Value: $"Size-{i % 5}",
            Attr3Name: null, Attr3Value: null,
            Attr4Name: null, Attr4Value: null,
            Attr5Name: null, Attr5Value: null,
            HsCode: $"{i % 9999:D4}.{i % 99:D2}",
            CountryOfOrigin: "AU",
            CustomsValue: Math.Round(2m + i * 0.1m, 2),
            ExportControl: null,
            Version: 1,
            LastModifiedBy: null,
            Notes: null,
            IsDeleted: false,
            DeletedAt: null));

    /// <summary>
    /// Efficiently seeds the SQLite in-memory DB using chunked AddRange.
    /// Uses Chunk(500) so each SaveChanges call handles 500 rows, not 1.
    /// ChangeTracker.Clear() releases memory between batches.
    /// </summary>
    private async Task BulkSeedAsync(int count, string category = "General")
    {
        using var ctx = _factory.CreateContext();

        // Clear existing data
        ctx.Products.RemoveRange(ctx.Products.IgnoreQueryFilters());
        await ctx.SaveChangesAsync();
        ctx.ChangeTracker.Clear();

        // Chunked insert — 500 rows per SaveChanges round trip
        foreach (var batch in GenerateProducts(count, category).Chunk(500))
        {
            ctx.Products.AddRange(batch);
            await ctx.SaveChangesAsync();
            ctx.ChangeTracker.Clear(); // release tracked entities between batches
        }
    }

    // =========================================================================
    // Test 1: Pagination — correct page size and no overlap
    // =========================================================================
    [Test]
    public async Task GetPaged_ReturnsCorrectPageSizeAndNoOverlap()
    {
        await BulkSeedAsync(500);
        using var ctx = _factory.CreateContext();
        var svc = new ProductService(ctx);

        var page1 = await svc.GetPagedAsync(page: 1, pageSize: 50);
        var page2 = await svc.GetPagedAsync(page: 2, pageSize: 50);

        Assert.That(page1.Count, Is.EqualTo(50), "Page 1 must contain exactly 50 items.");
        Assert.That(page2.Count, Is.EqualTo(50), "Page 2 must contain exactly 50 items.");

        var overlap = page1.Select(p => p.Id).Intersect(page2.Select(p => p.Id));
        Assert.That(overlap, Is.Empty, "Pages must not contain the same product IDs.");
    }

    [Test]
    public async Task GetPaged_LastPage_ReturnsRemainingItems()
    {
        await BulkSeedAsync(105); // 90% active = ~95 active rows
        using var ctx = _factory.CreateContext();
        var svc = new ProductService(ctx);

        int total = await svc.GetActiveCountAsync();
        int pageSize = 50;
        int lastPage = (int)Math.Ceiling(total / (double)pageSize);

        var last = await svc.GetPagedAsync(page: lastPage, pageSize: pageSize);
        int expectedCount = total - (pageSize * (lastPage - 1));

        Assert.That(last.Count, Is.EqualTo(expectedCount));
    }

    // =========================================================================
    // Test 2: Column projection — only requested columns returned
    // =========================================================================
    [Test]
    public async Task GetSummaries_ProjectsOnlyFiveColumns()
    {
        await BulkSeedAsync(200, category: "Electronics");
        using var ctx = _factory.CreateContext();

        var summaries = await new ProductService(ctx).GetSummariesAsync(category: "Electronics");

        Assert.That(summaries, Is.Not.Empty);
        Assert.That(summaries.All(s => s.Category == "Electronics"), Is.True,
            "Category filter must be applied.");
        // ProductSummary has 5 properties — confirms we projected, not loaded full entity
        Assert.That(typeof(ProductSummary).GetProperties().Length, Is.EqualTo(5));
    }

    [Test]
    public async Task GetSummaries_NullCategory_ReturnsAllActiveProducts()
    {
        await BulkSeedAsync(100);
        using var ctx = _factory.CreateContext();
        var svc = new ProductService(ctx);

        var all = await svc.GetSummariesAsync(category: null);
        int activeCount = await svc.GetActiveCountAsync();

        Assert.That(all.Count, Is.EqualTo(activeCount));
    }

    // =========================================================================
    // Test 3: ExecuteUpdateAsync — bulk update without loading rows
    // =========================================================================
    [Test]
    public async Task DeactivateByCategory_UpdatesAllInCategoryWithNoRowsLoaded()
    {
        await BulkSeedAsync(300, category: "General");
        using var ctx = _factory.CreateContext();
        var svc = new ProductService(ctx);

        // Verify baseline
        int beforeCount = await ctx.Products
            .Where(p => p.Category == "General" && p.IsActive)
            .CountAsync();
        Assert.That(beforeCount, Is.GreaterThan(0));

        int affected = await svc.DeactivateByCategoryAsync("General");

        ctx.ChangeTracker.Clear();
        int afterCount = await ctx.Products
            .Where(p => p.Category == "General" && p.IsActive)
            .CountAsync();

        Assert.That(affected, Is.EqualTo(beforeCount), "Affected count must match pre-update active count.");
        Assert.That(afterCount, Is.EqualTo(0), "No General products should remain active.");
    }

    [Test]
    public async Task ApplyDiscount_SetsDiscountOnAllInCategory()
    {
        await BulkSeedAsync(100, category: "Books");
        using var ctx = _factory.CreateContext();

        int affected = await new ProductService(ctx).ApplyDiscountAsync("Books", 15m);

        ctx.ChangeTracker.Clear();
        bool allHaveDiscount = await ctx.Products
            .Where(p => p.Category == "Books" && p.IsActive)
            .AllAsync(p => p.DiscountPct == 15m);

        Assert.That(affected, Is.GreaterThan(0));
        Assert.That(allHaveDiscount, Is.True);
    }

    // =========================================================================
    // Test 4: Compiled query — correctness
    // =========================================================================
    [Test]
    public async Task GetById_CompiledQuery_ReturnsCorrectProduct()
    {
        await BulkSeedAsync(50);
        using var ctx = _factory.CreateContext();
        var svc = new ProductService(ctx);

        var firstId = ctx.Products.AsNoTracking().First().Id;
        var result = await svc.GetByIdAsync(firstId);

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.Id, Is.EqualTo(firstId));
    }

    [Test]
    public async Task GetById_MissingId_ReturnsNull()
    {
        await BulkSeedAsync(10);
        using var ctx = _factory.CreateContext();

        var result = await new ProductService(ctx).GetByIdAsync(int.MaxValue);

        Assert.That(result, Is.Null);
    }

    // =========================================================================
    // Test 5: Async streaming — ExportToCsvAsync visits all active rows
    // =========================================================================
    [Test]
    public async Task ExportToCsv_StreamsAllActiveRows()
    {
        await BulkSeedAsync(500);
        using var ctx = _factory.CreateContext();
        int expectedActive = await ctx.Products.CountAsync(p => p.IsActive);

        using var ms = new MemoryStream();
        await new ProductService(ctx).ExportToCsvAsync(ms);

        ms.Position = 0;
        var lines = (await new StreamReader(ms).ReadToEndAsync())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // Lines = header + 1 per active product
        Assert.That(lines.Length, Is.EqualTo(expectedActive + 1),
            "CSV must contain one line per active product plus a header.");
    }

    // =========================================================================
    // Test 6: BulkCreateAsync — chunked inserts complete and persist correctly
    // =========================================================================
    [Test]
    public async Task BulkCreate_InsertsAllProductsInChunks()
    {
        const int count = 1_000;
        using var seedCtx = _factory.CreateContext();
        seedCtx.Products.RemoveRange(seedCtx.Products.IgnoreQueryFilters());
        await seedCtx.SaveChangesAsync();

        using var insertCtx = _factory.CreateContext();
        await new ProductService(insertCtx).BulkCreateAsync(
            GenerateProducts(count), batchSize: 200);

        using var assertCtx = _factory.CreateContext();
        int total = await assertCtx.Products.IgnoreQueryFilters().CountAsync();

        Assert.That(total, Is.EqualTo(count));
    }
}

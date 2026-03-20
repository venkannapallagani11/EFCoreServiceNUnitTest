using EfCoreSpike.Api.Models;
using EfCoreSpike.Api.Services;
using EfCoreSpike.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace EfCoreSpike.Tests.Services;

/// <summary>
/// Service-layer tests using SQLite in-memory database (NUnit).
///
/// Key patterns:
///   - SqliteDbContextFactory shared via [OneTimeSetUp]
///   - ChangeTracker.Clear() before re-querying so asserts hit the DB
///   - SeedAsync clears then re-inserts to give each test a known baseline
/// </summary>
[TestFixture]
public class ProductServiceSqliteTests
{
    private SqliteDbContextFactory _factory = null!;

    [OneTimeSetUp]
    public void OneTimeSetup() => _factory = new SqliteDbContextFactory();

    [OneTimeTearDown]
    public void OneTimeTearDown() => _factory.Dispose();

    private ProductService Svc()
    {
        var context = _factory.CreateContext();
        return new ProductService(context);
    }

    private async Task SeedAsync(params Product[] products)
    {
        using var context = _factory.CreateContext();
        context.Products.RemoveRange(context.Products.IgnoreQueryFilters());
        await context.SaveChangesAsync();

        if (products.Length > 0)
        {
            context.Products.AddRange(products);
            await context.SaveChangesAsync();
        }
    }

    // -----------------------------------------------------------------------
    // Query tests
    // -----------------------------------------------------------------------

    [Test]
    public async Task GetActiveProducts_ReturnsResultsOrderedByName()
    {
        await SeedAsync(
            MakeProduct("Zebra", 50m, active: true),
            MakeProduct("Apple", 10m, active: true),
            MakeProduct("Mango", 30m, active: true));

        var result = await Svc().GetActiveProductsAsync();

        Assert.That(
            result.Select(p => p.Name).ToArray(),
            Is.EqualTo(new[] { "Apple", "Mango", "Zebra" }));
    }

    [Test]
    public async Task GetActiveProducts_OnlyActiveProductsReturned()
    {
        await SeedAsync(
            MakeProduct("Active1",   10m, active: true),
            MakeProduct("Inactive1", 20m, active: false),
            MakeProduct("Active2",   30m, active: true));

        var result = await Svc().GetActiveProductsAsync();

        Assert.That(result.All(p => p.IsActive), Is.True);
        Assert.That(result.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task GetSummaries_ProjectsOnlyRequestedColumns()
    {
        await SeedAsync(
            MakeProduct("P1", 10m, active: true, category: "Electronics"),
            MakeProduct("P2", 20m, active: true, category: "Books"),
            MakeProduct("P3", 30m, active: false, category: "Electronics"));

        var result = await Svc().GetSummariesAsync(category: "Electronics");

        Assert.That(result.Count, Is.EqualTo(1)); // only active Electronics
        Assert.That(result[0].Name, Is.EqualTo("P1"));
        Assert.That(result[0].Category, Is.EqualTo("Electronics"));
    }

    [Test]
    public async Task GetPaged_ReturnsCorrectPageAndSize()
    {
        // Seed 10 products, fetch page 2 of size 3
        var all = Enumerable.Range(1, 10)
            .Select(i => MakeProduct($"Product-{i:D3}", i * 1m, active: true))
            .ToArray();
        await SeedAsync(all);

        var page2 = await Svc().GetPagedAsync(page: 2, pageSize: 3);

        Assert.That(page2.Count, Is.EqualTo(3));
    }

    // -----------------------------------------------------------------------
    // Command / persistence tests
    // -----------------------------------------------------------------------

    [Test]
    public async Task CreateProduct_ValidInput_PersistsAndReturnsId()
    {
        await SeedAsync();
        var svc = Svc();

        var product = await svc.CreateProductAsync("NewProduct", 9.99m);

        Assert.That(product.Id, Is.Not.EqualTo(0));
        Assert.That(product.Name, Is.EqualTo("NewProduct"));
        Assert.That(product.IsActive, Is.True);
    }

    [Test]
    public async Task DeactivateAsync_ExistingProduct_SetsIsActiveFalse()
    {
        await SeedAsync(MakeProduct("ToDeactivate", 10m, active: true));
        using var ctx = _factory.CreateContext();
        var id = ctx.Products.First(p => p.Name == "ToDeactivate").Id;

        var success = await Svc().DeactivateAsync(id);

        ctx.ChangeTracker.Clear();
        var updated = await ctx.Products.FindAsync(id);
        Assert.That(success, Is.True);
        Assert.That(updated!.IsActive, Is.False);
    }

    [Test]
    public async Task DeactivateAsync_NonExistentId_ReturnsFalse()
    {
        await SeedAsync();
        var success = await Svc().DeactivateAsync(99999);
        Assert.That(success, Is.False);
    }

    // -----------------------------------------------------------------------
    // Business rule tests
    // -----------------------------------------------------------------------

    [Test]
    public void CreateProduct_NegativePrice_ThrowsArgumentException()
    {
        Assert.ThrowsAsync<ArgumentException>(
            () => Svc().CreateProductAsync("Bad", -5m));
    }

    [Test]
    public void CreateProduct_ZeroPrice_ThrowsArgumentException()
    {
        Assert.ThrowsAsync<ArgumentException>(
            () => Svc().CreateProductAsync("Zero", 0m));
    }

    // -----------------------------------------------------------------------
    // Constraint tests — enforced by real SQLite
    // -----------------------------------------------------------------------

    [Test]
    public void CreateProduct_DuplicateName_ThrowsDbUpdateException()
    {
        Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await SeedAsync(MakeProduct("UniqueProduct", 10m, active: true));
            await Svc().CreateProductAsync("UniqueProduct", 20m);
        });
    }

    // -----------------------------------------------------------------------
    // Bulk operation tests (EF Core 7+ patterns)
    // -----------------------------------------------------------------------

    [Test]
    public async Task DeactivateByCategory_UpdatesAllWithoutLoadingRows()
    {
        await SeedAsync(
            MakeProduct("E1", 10m, active: true, category: "Electronics"),
            MakeProduct("E2", 20m, active: true, category: "Electronics"),
            MakeProduct("B1", 30m, active: true, category: "Books"));

        using var ctx = _factory.CreateContext();
        int affected = await new ProductService(ctx).DeactivateByCategoryAsync("Electronics");

        ctx.ChangeTracker.Clear();
        int remaining = await ctx.Products
            .Where(p => p.Category == "Electronics" && p.IsActive)
            .CountAsync();

        Assert.That(affected, Is.EqualTo(2));
        Assert.That(remaining, Is.EqualTo(0));
    }

    // -----------------------------------------------------------------------
    // Helper — creates a minimal Product with required fields set
    // -----------------------------------------------------------------------
    private static Product MakeProduct(
        string name,
        decimal price,
        bool active = true,
        string category = "General")
        => new(
            Id: 0, Name: name, Price: price, IsActive: active,
            Sku: $"SKU-{name.Replace(" ", "")}"[..Math.Min(50, $"SKU-{name}".Length)],
            Category: category, SubCategory: "Default",
            SupplierId: 1, SupplierCode: "DEF001",
            CreatedAt: DateTime.UtcNow, UpdatedAt: DateTime.UtcNow, CreatedBy: "test",
            WeightKg: 1, LengthCm: 10, WidthCm: 10, HeightCm: 10,
            UnitsPerCarton: 1, UnitOfMeasure: "EA",
            CostPrice: price * 0.5m, WholesalePrice: price * 0.8m, RrpPrice: price,
            TaxRate: 0.10m, CurrencyCode: "AUD", TaxClass: "Standard",
            DiscountPct: 0, IsTaxable: true,
            StockOnHand: 10, StockReserved: 0, ReorderPoint: 5,
            ReorderQty: 10, LeadTimeDays: 7,
            WarehouseLocation: "A", BinCode: "A1",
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
}

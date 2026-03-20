using EfCoreSpike.Api.Data;
using EfCoreSpike.Api.Models;
using EfCoreSpike.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;   // IAsyncQueryProvider
using Moq;
using NUnit.Framework;
using System.Linq.Expressions;

namespace EfCoreSpike.Tests.Services;

/// <summary>
/// Spike — Approach 1: Mock DbSet using Moq.
///
/// HOW IT WORKS
/// ============
/// EF Core's DbSet&lt;T&gt; does not implement IEnumerable directly in a way that
/// Moq can intercept by default. To make async LINQ methods work (ToListAsync,
/// FirstOrDefaultAsync, etc.) we must provide a custom IAsyncEnumerable shim.
///
/// The helper method MockDbSet&lt;T&gt; below wires up:
///   - IQueryable provider + expression + type
///   - IAsyncEnumerable via TestAsyncEnumerator
///   - FindAsync support (for FindAsync / FindAsync(object[]))
///
/// WHEN TO USE MOCKING
/// ===================
/// Use Moq only for interaction-verification tests — confirming that a specific
/// DbSet method (Add, Remove, SaveChangesAsync) was called with the right args.
/// For query logic and business rules, prefer SQLite in-memory (see SqliteTests).
/// </summary>
[TestFixture]
public class ProductServiceMockTests
{
    // =========================================================================
    // Helper — creates a mock DbSet wired for async EF Core LINQ operations
    // =========================================================================
    private static Mock<DbSet<T>> MockDbSet<T>(IList<T> data) where T : class
    {
        var queryable = data.AsQueryable();
        var mockSet = new Mock<DbSet<T>>();

        // Wire IQueryable
        mockSet.As<IQueryable<T>>().Setup(m => m.Provider)
            .Returns(new TestAsyncQueryProvider<T>(queryable.Provider));
        mockSet.As<IQueryable<T>>().Setup(m => m.Expression).Returns(queryable.Expression);
        mockSet.As<IQueryable<T>>().Setup(m => m.ElementType).Returns(queryable.ElementType);
        mockSet.As<IQueryable<T>>().Setup(m => m.GetEnumerator()).Returns(() => queryable.GetEnumerator());

        // Wire IAsyncEnumerable
        mockSet.As<IAsyncEnumerable<T>>()
            .Setup(m => m.GetAsyncEnumerator(It.IsAny<CancellationToken>()))
            .Returns(new TestAsyncEnumerator<T>(queryable.GetEnumerator()));

        return mockSet;
    }

    // =========================================================================
    // Acceptance Criterion 1 — Evaluate mocking DbContext / DbSet
    // =========================================================================

    [Test]
    public async Task GetActiveProducts_ReturnsOnlyActiveProducts()
    {
        // Arrange
        var products = new List<Product>
        {
            MakeProduct(1, "Active A",   10m, active: true),
            MakeProduct(2, "Inactive B", 20m, active: false),
            MakeProduct(3, "Active C",   30m, active: true),
        };

        var mockSet = MockDbSet(products);
        var mockDb  = new Mock<AppDbContext>(MockDbContext.Options);
        mockDb.Setup(db => db.Products).Returns(mockSet.Object);

        var svc = new ProductService(mockDb.Object);

        // Act
        var result = await svc.GetActiveProductsAsync();

        // Assert
        Assert.That(result.Count, Is.EqualTo(2));
        Assert.That(result.All(p => p.IsActive), Is.True);
    }

    [Test]
    public async Task GetActiveProducts_OrderedAlphabetically()
    {
        var products = new List<Product>
        {
            MakeProduct(1, "Zebra",  50m, active: true),
            MakeProduct(2, "Apple",  10m, active: true),
            MakeProduct(3, "Mango",  30m, active: true),
        };

        var mockSet = MockDbSet(products);
        var mockDb  = new Mock<AppDbContext>(MockDbContext.Options);
        mockDb.Setup(db => db.Products).Returns(mockSet.Object);

        var result = await new ProductService(mockDb.Object).GetActiveProductsAsync();

        Assert.That(
            result.Select(p => p.Name).ToArray(),
            Is.EqualTo(new[] { "Apple", "Mango", "Zebra" }));
    }

    // =========================================================================
    // Acceptance Criterion 2 — Interaction verification (Moq's strength)
    // =========================================================================

    [Test]
    public async Task CreateProduct_CallsAddAndSaveChanges()
    {
        var products = new List<Product>();
        var mockSet  = MockDbSet(products);
        var mockDb   = new Mock<AppDbContext>(MockDbContext.Options);
        mockDb.Setup(db => db.Products).Returns(mockSet.Object);
        mockDb.Setup(db => db.SaveChangesAsync(It.IsAny<CancellationToken>()))
              .ReturnsAsync(1);

        await new ProductService(mockDb.Object).CreateProductAsync("Widget", 9.99m);

        mockSet.Verify(s => s.Add(It.Is<Product>(p => p.Name == "Widget")), Times.Once);
        mockDb.Verify(db => db.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public void CreateProduct_NegativePrice_ThrowsBeforeTouchingDb()
    {
        var mockSet = MockDbSet(new List<Product>());
        var mockDb  = new Mock<AppDbContext>(MockDbContext.Options);
        mockDb.Setup(db => db.Products).Returns(mockSet.Object);

        Assert.ThrowsAsync<ArgumentException>(
            () => new ProductService(mockDb.Object).CreateProductAsync("Bad", -1m));

        // SaveChanges must never be called for invalid input
        mockDb.Verify(db => db.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void CreateProduct_ZeroPrice_ThrowsArgumentException()
    {
        var mockDb = new Mock<AppDbContext>(MockDbContext.Options);
        mockDb.Setup(db => db.Products).Returns(MockDbSet(new List<Product>()).Object);

        var ex = Assert.ThrowsAsync<ArgumentException>(
            () => new ProductService(mockDb.Object).CreateProductAsync("Zero", 0m));

        Assert.That(ex!.ParamName, Is.EqualTo("price"));
    }

    [Test]
    public async Task DeactivateAsync_NotFound_ReturnsFalse()
    {
        var mockSet = MockDbSet(new List<Product>());
        var mockDb  = new Mock<AppDbContext>(MockDbContext.Options);
        mockDb.Setup(db => db.Products).Returns(mockSet.Object);
        mockSet.Setup(s => s.FindAsync(It.IsAny<object[]>(), It.IsAny<CancellationToken>()))
               .ReturnsAsync((Product?)null);

        var result = await new ProductService(mockDb.Object).DeactivateAsync(999);

        Assert.That(result, Is.False);
        mockDb.Verify(db => db.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static Product MakeProduct(int id, string name, decimal price, bool active)
        => new(
            Id: id, Name: name, Price: price, IsActive: active,
            Sku: $"SKU{id:D4}", Category: "General", SubCategory: "Default",
            SupplierId: 1, SupplierCode: "DEF001",
            CreatedAt: DateTime.UtcNow, UpdatedAt: DateTime.UtcNow, CreatedBy: "test",
            WeightKg: 1m, LengthCm: 10m, WidthCm: 10m, HeightCm: 10m,
            UnitsPerCarton: 1, UnitOfMeasure: "EA",
            CostPrice: price * 0.5m, WholesalePrice: price * 0.8m, RrpPrice: price,
            TaxRate: 0.10m, CurrencyCode: "AUD", TaxClass: "Standard",
            DiscountPct: 0m, IsTaxable: true,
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

// =============================================================================
// Mock DbContext options helper — provides an in-memory placeholder just so
// the DbContext constructor does not throw when Moq instantiates it.
// =============================================================================
internal static class MockDbContext
{
    public static DbContextOptions<AppDbContext> Options { get; } =
        new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase("MockDb_" + Guid.NewGuid())
            .Options;
}

// =============================================================================
// Async shims — required so EF Core async LINQ methods work with Moq.
// Without these, ToListAsync() / FirstOrDefaultAsync() throw NotImplementedException.
//
// IAsyncQueryProvider is in Microsoft.EntityFrameworkCore.Query — that using
// directive at the top of the file is what makes this compile.
// =============================================================================

internal class TestAsyncQueryProvider<TEntity> : IAsyncQueryProvider
{
    private readonly IQueryProvider _inner;

    public TestAsyncQueryProvider(IQueryProvider inner) => _inner = inner;

    // --- IQueryProvider members ---
    public IQueryable CreateQuery(Expression expression)
        => new TestAsyncEnumerable<TEntity>(expression);

    public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
        => new TestAsyncEnumerable<TElement>(expression);

    public object? Execute(Expression expression)
        => _inner.Execute(expression);

    public TResult Execute<TResult>(Expression expression)
        => _inner.Execute<TResult>(expression);

    // --- IAsyncQueryProvider member ---
    // TResult is Task<T> for ToListAsync, Task<bool> for AnyAsync, etc.
    public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default)
    {
        // Unwrap the inner T from Task<T>
        var resultType = typeof(TResult).GetGenericArguments()[0];

        // Call the synchronous Execute<T> on the inner IQueryProvider
        var syncResult = typeof(IQueryProvider)
            .GetMethod(nameof(IQueryProvider.Execute))!
            .MakeGenericMethod(resultType)
            .Invoke(_inner, new object[] { expression });

        // Wrap in Task.FromResult<T>(syncResult) to satisfy Task<T>
        return (TResult)typeof(Task)
            .GetMethod(nameof(Task.FromResult))!
            .MakeGenericMethod(resultType)
            .Invoke(null, new[] { syncResult })!;
    }
}

internal class TestAsyncEnumerable<T> : EnumerableQuery<T>, IAsyncEnumerable<T>, IQueryable<T>
{
    public TestAsyncEnumerable(IEnumerable<T> enumerable) : base(enumerable) { }
    public TestAsyncEnumerable(Expression expression) : base(expression) { }

    // Override Provider so Moq-backed queries use our async-capable provider
    IQueryProvider IQueryable.Provider => new TestAsyncQueryProvider<T>(this);

    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => new TestAsyncEnumerator<T>(this.AsEnumerable().GetEnumerator());
}

internal class TestAsyncEnumerator<T> : IAsyncEnumerator<T>
{
    private readonly IEnumerator<T> _inner;
    public TestAsyncEnumerator(IEnumerator<T> inner) => _inner = inner;
    public T Current => _inner.Current;
    public ValueTask<bool> MoveNextAsync() => ValueTask.FromResult(_inner.MoveNext());
    public ValueTask DisposeAsync() { _inner.Dispose(); return ValueTask.CompletedTask; }
}

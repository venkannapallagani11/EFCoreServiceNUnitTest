namespace EfCoreSpike.Api.Models;

/// <summary>
/// Wide entity — 100 columns, designed for 20K+ row tables.
/// For read operations, project into ProductSummary or ProductCard
/// rather than loading the full record.
/// </summary>
public record Product(
    int Id,
    string Name,
    decimal Price,
    bool IsActive,

    // Core identity
    string Sku,
    string Category,
    string SubCategory,
    int SupplierId,
    string SupplierCode,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string CreatedBy,

    // Physical / measurement
    decimal WeightKg,
    decimal LengthCm,
    decimal WidthCm,
    decimal HeightCm,
    int UnitsPerCarton,
    string UnitOfMeasure,

    // Pricing / financial
    decimal CostPrice,
    decimal WholesalePrice,
    decimal RrpPrice,
    decimal TaxRate,
    string CurrencyCode,
    string TaxClass,
    decimal DiscountPct,
    bool IsTaxable,

    // Inventory
    int StockOnHand,
    int StockReserved,
    int ReorderPoint,
    int ReorderQty,
    int LeadTimeDays,
    string WarehouseLocation,
    string BinCode,
    bool IsBackorderable,

    // Status flags
    bool IsFeatured,
    bool IsNewArrival,
    bool IsClearance,
    bool IsDigital,
    bool RequiresShipping,
    bool IsHazardous,
    bool HasSerialNumber,
    bool IsBatchTracked,

    // Descriptions / content
    string Description,
    string ShortDescription,
    string MetaTitle,
    string MetaDescription,
    string MetaKeywords,
    string Tags,
    string SearchKeywords,

    // Images / media
    string ImageUrl,
    string ThumbnailUrl,
    string? Image2Url,
    string? Image3Url,
    string? VideoUrl,

    // Custom attributes (up to 5 pairs)
    string? Attr1Name, string? Attr1Value,
    string? Attr2Name, string? Attr2Value,
    string? Attr3Name, string? Attr3Value,
    string? Attr4Name, string? Attr4Value,
    string? Attr5Name, string? Attr5Value,

    // Logistics
    string? HsCode,
    string? CountryOfOrigin,
    decimal? CustomsValue,
    string? ExportControl,

    // Audit / versioning
    int Version,
    string? LastModifiedBy,
    string? Notes,
    bool IsDeleted,
    DateTime? DeletedAt
);

// ---- Projection DTOs — load only what each screen needs ----

/// <summary>Lightweight list view. 5 columns instead of 100.</summary>
public record ProductSummary(int Id, string Name, decimal Price, bool IsActive, string Category);

/// <summary>Card/tile view for featured product display.</summary>
public record ProductCard(int Id, string Name, decimal Price, string ThumbnailUrl, bool IsFeatured);

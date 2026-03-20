namespace EfCoreSpike.Api.Models;

/// <summary>
/// Order header.
///
/// IMPORTANT: Must be a class (not a positional record) because EF Core cannot
/// bind navigation properties (Items) through record constructor parameters.
/// EF Core raises:
///   "No suitable constructor was found — Cannot bind 'Items'"
/// when a navigation collection appears in a record's primary constructor.
/// </summary>
public class Order
{
    public int Id { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public DateTime OrderDate { get; set; }
    public decimal TotalAmount { get; set; }
    public string Status { get; set; } = string.Empty;

    // Navigation property — must NOT be a constructor parameter
    public List<OrderItem> Items { get; set; } = new();
}

/// <summary>
/// Order line item — also a class for consistency and EF Core compatibility.
/// </summary>
public class OrderItem
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public int ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

namespace ShopCore.Core;

public sealed class Product
{
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public required string Category { get; set; }
    public long PriceCents { get; set; }

    /// <summary>Units physically in the warehouse.</summary>
    public int StockOnHand { get; set; }

    /// <summary>Units held by unpaid checkouts. Available = OnHand - Reserved.</summary>
    public int StockReserved { get; set; }

    public bool Active { get; set; } = true;

    public int Available => StockOnHand - StockReserved;
}

public sealed class CartLine
{
    public required string Sku { get; set; }
    public int Quantity { get; set; }
}

public sealed class Cart
{
    public required string Id { get; set; }
    public required string CustomerId { get; set; }
    public List<CartLine> Lines { get; set; } = new();
    public List<string> CouponCodes { get; set; } = new();

    public void Add(string sku, int quantity)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity), "quantity must be positive");
        var line = Lines.FirstOrDefault(l => l.Sku == sku);
        if (line is null) Lines.Add(new CartLine { Sku = sku, Quantity = quantity });
        else line.Quantity += quantity;
    }

    /// <summary>Sets an absolute quantity; zero removes the line.</summary>
    public void SetQuantity(string sku, int quantity)
    {
        if (quantity < 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        var line = Lines.FirstOrDefault(l => l.Sku == sku);
        if (quantity == 0)
        {
            if (line is not null) Lines.Remove(line);
            return;
        }
        if (line is null) Lines.Add(new CartLine { Sku = sku, Quantity = quantity });
        else line.Quantity = quantity;
    }

    public bool ApplyCoupon(string code)
    {
        code = code.Trim().ToUpperInvariant();
        if (code.Length == 0 || CouponCodes.Contains(code)) return false;
        CouponCodes.Add(code);
        return true;
    }

    public bool IsEmpty => Lines.Count == 0;
}

public sealed class ShopException(string message) : Exception(message);

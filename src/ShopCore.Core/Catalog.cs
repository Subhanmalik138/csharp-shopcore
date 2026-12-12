namespace ShopCore.Core;

/// <summary>The product catalog plus stock bookkeeping. SKUs are the identity; names are display only.</summary>
public sealed class Catalog
{
    private readonly Dictionary<string, Product> _bySku = new(StringComparer.OrdinalIgnoreCase);

    public Catalog() { }
    public Catalog(IEnumerable<Product> products)
    {
        foreach (var p in products) _bySku[p.Sku] = p;
    }

    public IReadOnlyCollection<Product> Products => _bySku.Values;

    public Product Upsert(Product product)
    {
        if (string.IsNullOrWhiteSpace(product.Sku)) throw new ShopException("sku is required");
        if (product.PriceCents < 0) throw new ShopException($"price for {product.Sku} cannot be negative");
        if (product.StockOnHand < 0) throw new ShopException($"stock for {product.Sku} cannot be negative");
        product.Sku = product.Sku.Trim().ToUpperInvariant();
        if (_bySku.TryGetValue(product.Sku, out var existing))
        {
            // An upsert edits the listing; it must not silently drop units
            // that unpaid checkouts are holding.
            product.StockReserved = existing.StockReserved;
            if (product.StockOnHand < product.StockReserved)
                throw new ShopException(
                    $"cannot set stock of {product.Sku} to {product.StockOnHand}: {product.StockReserved} units are reserved");
        }
        _bySku[product.Sku] = product;
        return product;
    }

    public Product Get(string sku) =>
        _bySku.TryGetValue(sku.Trim(), out var p) ? p : throw new ShopException($"unknown sku: {sku}");

    public bool TryGet(string sku, out Product product) => _bySku.TryGetValue(sku.Trim(), out product!);

    /// <summary>Case-insensitive substring search over sku, name and category. Inactive products are hidden.</summary>
    public List<Product> Search(string? query, string? category = null)
    {
        IEnumerable<Product> q = _bySku.Values.Where(p => p.Active);
        if (!string.IsNullOrWhiteSpace(category))
            q = q.Where(p => p.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query))
            q = q.Where(p =>
                p.Sku.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Category.Contains(query, StringComparison.OrdinalIgnoreCase));
        return q.OrderBy(p => p.Sku).ToList();
    }

    public List<Product> LowStock(int threshold) =>
        _bySku.Values.Where(p => p.Active && p.Available <= threshold)
            .OrderBy(p => p.Available).ThenBy(p => p.Sku).ToList();
}

namespace ShopCore.Core;

public sealed record DayRevenue(string Day, int Orders, long RevenueCents);
public sealed record ProductSales(string Sku, string Name, int Units, long RevenueCents);

/// <summary>
/// Read-only views over orders. Revenue counts orders that kept the money:
/// cancelled and refunded orders are excluded everywhere, so the numbers a
/// report shows are the numbers the bank account agrees with.
/// </summary>
public static class Reports
{
    private static bool CountsAsRevenue(Order o) =>
        o.Status is not (OrderStatus.Cancelled or OrderStatus.Refunded or OrderStatus.PendingPayment);

    public static List<DayRevenue> RevenueByDay(IEnumerable<Order> orders) =>
        orders.Where(CountsAsRevenue)
            .GroupBy(o => o.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd"))
            .OrderBy(g => g.Key)
            .Select(g => new DayRevenue(g.Key, g.Count(), g.Sum(o => o.TotalCents)))
            .ToList();

    public static List<ProductSales> TopProducts(IEnumerable<Order> orders, int limit = 10) =>
        orders.Where(CountsAsRevenue)
            .SelectMany(o => o.Lines)
            .GroupBy(l => l.Sku)
            .Select(g => new ProductSales(
                g.Key,
                g.First().Name,
                g.Sum(l => l.Quantity),
                g.Sum(l => l.UnitPriceCents * l.Quantity - l.LineDiscountCents)))
            .OrderByDescending(p => p.RevenueCents)
            .ThenBy(p => p.Sku)
            .Take(limit)
            .ToList();

    public static Dictionary<OrderStatus, int> OrdersByStatus(IEnumerable<Order> orders) =>
        orders.GroupBy(o => o.Status).ToDictionary(g => g.Key, g => g.Count());

    public static long TotalRevenueCents(IEnumerable<Order> orders) =>
        orders.Where(CountsAsRevenue).Sum(o => o.TotalCents);

    public static long AverageOrderCents(IEnumerable<Order> orders)
    {
        var counted = orders.Where(CountsAsRevenue).ToList();
        return counted.Count == 0 ? 0 : counted.Sum(o => o.TotalCents) / counted.Count;
    }

    /// <summary>Share of revenue given away as discounts, in basis points.</summary>
    public static int DiscountRateBasisPoints(IEnumerable<Order> orders)
    {
        var counted = orders.Where(CountsAsRevenue).ToList();
        var gross = counted.Sum(o => o.SubtotalCents);
        return gross == 0 ? 0 : (int)(counted.Sum(o => o.DiscountCents) * 10_000 / gross);
    }
}

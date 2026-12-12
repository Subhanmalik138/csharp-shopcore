namespace ShopCore.Core;

public enum PromotionKind
{
    /// <summary>Automatic: percent off every line in a category.</summary>
    PercentOffCategory,
    /// <summary>Coupon: percent off the order (after line discounts).</summary>
    PercentOffOrder,
    /// <summary>Coupon: fixed amount off, optionally gated on a minimum subtotal.</summary>
    FixedOffOrder,
    /// <summary>Automatic: buy X of a SKU, get Y free (cheapest interpretation: same SKU).</summary>
    BuyXGetYFree,
    /// <summary>Automatic: standard shipping is free once the discounted subtotal reaches a threshold.</summary>
    FreeShippingThreshold,
}

public sealed class Promotion
{
    public required string Code { get; set; }          // coupon code, or a label for automatic promos
    public PromotionKind Kind { get; set; }
    public bool RequiresCoupon { get; set; }
    public int PercentBasisPoints { get; set; }        // 1000 = 10%
    public long FixedOffCents { get; set; }
    public long MinSubtotalCents { get; set; }
    public string? Category { get; set; }
    public string? Sku { get; set; }
    public int BuyQuantity { get; set; }
    public int FreeQuantity { get; set; }
    public long FreeShippingThresholdCents { get; set; }
    public bool Active { get; set; } = true;

    public static Promotion CategoryPercent(string label, string category, int percent) => new()
    {
        Code = label, Kind = PromotionKind.PercentOffCategory, Category = category,
        PercentBasisPoints = percent * 100,
    };

    public static Promotion CouponPercent(string code, int percent, long minSubtotalCents = 0) => new()
    {
        Code = code.ToUpperInvariant(), Kind = PromotionKind.PercentOffOrder, RequiresCoupon = true,
        PercentBasisPoints = percent * 100, MinSubtotalCents = minSubtotalCents,
    };

    public static Promotion CouponFixed(string code, long fixedOffCents, long minSubtotalCents = 0) => new()
    {
        Code = code.ToUpperInvariant(), Kind = PromotionKind.FixedOffOrder, RequiresCoupon = true,
        FixedOffCents = fixedOffCents, MinSubtotalCents = minSubtotalCents,
    };

    public static Promotion BuyXGetY(string label, string sku, int buy, int free) => new()
    {
        Code = label, Kind = PromotionKind.BuyXGetYFree, Sku = sku.ToUpperInvariant(),
        BuyQuantity = buy, FreeQuantity = free,
    };

    public static Promotion FreeShippingOver(string label, long thresholdCents) => new()
    {
        Code = label, Kind = PromotionKind.FreeShippingThreshold,
        FreeShippingThresholdCents = thresholdCents,
    };
}

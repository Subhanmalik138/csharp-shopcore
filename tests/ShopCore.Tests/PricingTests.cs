using ShopCore.Core;

namespace ShopCore.Tests;

public class PricingTests
{
    private readonly PricingEngine _pricing = new();

    private static Catalog Catalog() => new(new[]
    {
        new Product { Sku = "KB-01", Name = "Keyboard", Category = "Electronics", PriceCents = 8999, StockOnHand = 50 },
        new Product { Sku = "PN-01", Name = "Gel Pens", Category = "Stationery", PriceCents = 899, StockOnHand = 50 },
        new Product { Sku = "MG-01", Name = "Mug", Category = "Kitchen", PriceCents = 1499, StockOnHand = 50 },
    });

    private static Cart CartWith(params (string Sku, int Qty)[] lines)
    {
        var cart = new Cart { Id = "C1", CustomerId = "alice" };
        foreach (var (sku, qty) in lines) cart.Add(sku, qty);
        return cart;
    }

    [Fact]
    public void PlainQuoteAddsShippingAndTax()
    {
        // Mug $14.99, standard shipping $4.99, CA tax 7.25% of 1499 = 109.
        var q = _pricing.Quote(CartWith(("MG-01", 1)), Catalog(), [], "CA", ShippingMethod.Standard);
        Assert.Equal(1499, q.SubtotalCents);
        Assert.Equal(499, q.ShippingCents);
        Assert.Equal(109, q.TaxCents);
        Assert.Equal(2107, q.TotalCents);
    }

    [Fact]
    public void PickupHasNoShippingAndOregonNoTax()
    {
        var q = _pricing.Quote(CartWith(("MG-01", 1)), Catalog(), [], "OR", ShippingMethod.Pickup);
        Assert.Equal(1499, q.TotalCents);
    }

    [Fact]
    public void UnknownTaxRegionIsAnErrorNotZero()
    {
        Assert.Throws<ShopException>(() =>
            _pricing.Quote(CartWith(("MG-01", 1)), Catalog(), [], "XX", ShippingMethod.Pickup));
    }

    [Fact]
    public void CategoryPercentAppliesOnlyToThatCategory()
    {
        var promos = new[] { Promotion.CategoryPercent("ELEC-10", "Electronics", 10) };
        var q = _pricing.Quote(CartWith(("KB-01", 1), ("MG-01", 1)), Catalog(), promos, "OR", ShippingMethod.Pickup);
        Assert.Equal(900, q.LineDiscountCents); // 10% of 8999, rounded
        Assert.Contains("ELEC-10", q.AppliedPromotions);
    }

    [Fact]
    public void BuyTwoGetOneFreeNeedsCompleteGroups()
    {
        var promos = new[] { Promotion.BuyXGetY("PENS-B2G1", "PN-01", buy: 2, free: 1) };
        var five = _pricing.Quote(CartWith(("PN-01", 5)), Catalog(), promos, "OR", ShippingMethod.Pickup);
        Assert.Equal(899, five.LineDiscountCents); // one complete group of 3, 2 left over
        var six = _pricing.Quote(CartWith(("PN-01", 6)), Catalog(), promos, "OR", ShippingMethod.Pickup);
        Assert.Equal(1798, six.LineDiscountCents);
    }

    [Fact]
    public void CouponPercentSeesPostLineDiscountSubtotal()
    {
        var cart = CartWith(("KB-01", 1));
        cart.ApplyCoupon("WELCOME15");
        var promos = new[]
        {
            Promotion.CategoryPercent("ELEC-10", "Electronics", 10),
            Promotion.CouponPercent("WELCOME15", 15),
        };
        var q = _pricing.Quote(cart, Catalog(), promos, "OR", ShippingMethod.Pickup);
        // Line: 8999 - 900 = 8099. Coupon: 15% of 8099 = 1215 (1214.85 rounds up).
        Assert.Equal(1215, q.OrderDiscountCents);
        Assert.Equal(6884, q.TotalCents);
    }

    [Fact]
    public void PercentCouponAppliesBeforeFixedCoupon()
    {
        var cart = CartWith(("KB-01", 2)); // 17998
        cart.ApplyCoupon("SAVE10");
        cart.ApplyCoupon("WELCOME15");
        var promos = new[]
        {
            Promotion.CouponFixed("SAVE10", 1000),
            Promotion.CouponPercent("WELCOME15", 15),
        };
        var q = _pricing.Quote(cart, Catalog(), promos, "OR", ShippingMethod.Pickup);
        // 15% of 17998 = 2700, then fixed 1000 -> 3700 regardless of entry order.
        Assert.Equal(3700, q.OrderDiscountCents);
    }

    [Fact]
    public void CouponBelowMinimumSubtotalIsRejectedWithReason()
    {
        var cart = CartWith(("MG-01", 1));
        cart.ApplyCoupon("SAVE10");
        var promos = new[] { Promotion.CouponFixed("SAVE10", 1000, minSubtotalCents: 10_000) };
        var q = _pricing.Quote(cart, Catalog(), promos, "OR", ShippingMethod.Pickup);
        Assert.Equal(0, q.OrderDiscountCents);
        Assert.Single(q.RejectedCoupons);
        Assert.Contains("SAVE10", q.RejectedCoupons[0]);
    }

    [Fact]
    public void UnknownCouponIsRejectedNotIgnored()
    {
        var cart = CartWith(("MG-01", 1));
        cart.ApplyCoupon("BOGUS");
        var q = _pricing.Quote(cart, Catalog(), [], "OR", ShippingMethod.Pickup);
        Assert.Single(q.RejectedCoupons);
    }

    [Fact]
    public void FixedCouponNeverDiscountsBelowZero()
    {
        var cart = CartWith(("MG-01", 1)); // 1499
        cart.ApplyCoupon("MEGA");
        var promos = new[] { Promotion.CouponFixed("MEGA", 999_999) };
        var q = _pricing.Quote(cart, Catalog(), promos, "OR", ShippingMethod.Pickup);
        Assert.Equal(0, q.TotalCents);
    }

    [Fact]
    public void FreeShippingThresholdCheckedAfterDiscounts()
    {
        var promos = new[] { Promotion.FreeShippingOver("FREE-SHIP-80", 8000) };
        // Keyboard 8999 clears $80 before discounts.
        var over = _pricing.Quote(CartWith(("KB-01", 1)), Catalog(), promos, "OR", ShippingMethod.Standard);
        Assert.Equal(0, over.ShippingCents);
        // ...but a 15% coupon pulls the discounted subtotal (7649) back under.
        var cart = CartWith(("KB-01", 1));
        cart.ApplyCoupon("WELCOME15");
        var withCoupon = new[]
        {
            Promotion.FreeShippingOver("FREE-SHIP-80", 8000),
            Promotion.CouponPercent("WELCOME15", 15),
        };
        var under = _pricing.Quote(cart, Catalog(), withCoupon, "OR", ShippingMethod.Standard);
        Assert.Equal(499, under.ShippingCents);
    }

    [Fact]
    public void ExpressShippingIsNeverFree()
    {
        var promos = new[] { Promotion.FreeShippingOver("FREE-SHIP-75", 7500) };
        var q = _pricing.Quote(CartWith(("KB-01", 1)), Catalog(), promos, "OR", ShippingMethod.Express);
        Assert.Equal(PricingEngine.ExpressShippingCents, q.ShippingCents);
    }

    [Fact]
    public void EmptyCartCannotBeQuoted()
    {
        var cart = new Cart { Id = "C1", CustomerId = "alice" };
        Assert.Throws<ShopException>(() =>
            _pricing.Quote(cart, Catalog(), [], "CA", ShippingMethod.Standard));
    }
}

namespace ShopCore.Core;

public enum ShippingMethod { Standard, Express, Pickup }

public sealed class QuoteLine
{
    public required string Sku { get; init; }
    public required string Name { get; init; }
    public int Quantity { get; init; }
    public long UnitPriceCents { get; init; }
    public long LineSubtotalCents => UnitPriceCents * Quantity;
    public long LineDiscountCents { get; set; }
    public long LineTotalCents => LineSubtotalCents - LineDiscountCents;
}

public sealed class Quote
{
    public List<QuoteLine> Lines { get; init; } = new();
    public long SubtotalCents { get; init; }        // before any discount
    public long LineDiscountCents { get; init; }    // category + buy-X-get-Y
    public long OrderDiscountCents { get; init; }   // coupons
    public long ShippingCents { get; init; }
    public long TaxCents { get; init; }
    public int TaxRateBasisPoints { get; init; }
    public List<string> AppliedPromotions { get; init; } = new();
    public List<string> RejectedCoupons { get; init; } = new();

    public long DiscountCents => LineDiscountCents + OrderDiscountCents;
    public long TaxableCents => SubtotalCents - DiscountCents;
    public long TotalCents => TaxableCents + ShippingCents + TaxCents;
}

/// <summary>
/// Turns a cart into a priced quote. The order promotions apply in is a
/// deliberate, documented pipeline — it changes what the customer pays, so
/// it is fixed rather than emergent:
///
///   1. Line discounts (buy-X-get-Y first, then category percent on what
///      remains of the line — a free unit is not discounted twice).
///   2. Order coupons (percent before fixed; each coupon sees the subtotal
///      left by the previous one; minimum-subtotal gates are checked
///      against the post-line-discount subtotal the customer actually sees).
///   3. Shipping (free-standard threshold checked after all discounts).
///   4. Tax on the discounted merchandise total; shipping is not taxed.
///
/// A coupon that does not apply is reported in
/// <see cref="Quote.RejectedCoupons"/> with a reason instead of being
/// silently dropped — "my code did nothing" is a support ticket.
/// </summary>
public sealed class PricingEngine
{
    public const long StandardShippingCents = 499;
    public const long ExpressShippingCents = 1299;

    /// <summary>Sales-tax rates in basis points by region code. Unknown regions are an error, not 0%.</summary>
    private static readonly Dictionary<string, int> TaxRates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CA"] = 725, ["NY"] = 800, ["TX"] = 625, ["WA"] = 650, ["OR"] = 0, ["PK"] = 1800,
    };

    public static int TaxRateFor(string region) =>
        TaxRates.TryGetValue(region.Trim(), out var rate)
            ? rate
            : throw new ShopException($"unknown tax region: {region} (known: {string.Join(", ", TaxRates.Keys)})");

    public Quote Quote(Cart cart, Catalog catalog, IReadOnlyList<Promotion> promotions,
        string taxRegion, ShippingMethod shipping)
    {
        if (cart.IsEmpty) throw new ShopException("cannot quote an empty cart");

        var lines = cart.Lines.Select(l =>
        {
            var p = catalog.Get(l.Sku);
            if (!p.Active) throw new ShopException($"{p.Sku} is no longer sold");
            return new QuoteLine
            {
                Sku = p.Sku, Name = p.Name, Quantity = l.Quantity, UnitPriceCents = p.PriceCents,
            };
        }).ToList();
        var categoryOf = lines.ToDictionary(l => l.Sku, l => catalog.Get(l.Sku).Category);

        var active = promotions.Where(p => p.Active).ToList();
        var applied = new List<string>();

        // 1a. Buy-X-get-Y: complete (buy+free) groups earn the free units.
        foreach (var promo in active.Where(p => p.Kind == PromotionKind.BuyXGetYFree))
        {
            var line = lines.FirstOrDefault(l => l.Sku.Equals(promo.Sku, StringComparison.OrdinalIgnoreCase));
            if (line is null || promo.BuyQuantity <= 0 || promo.FreeQuantity <= 0) continue;
            var groups = line.Quantity / (promo.BuyQuantity + promo.FreeQuantity);
            var freeUnits = groups * promo.FreeQuantity;
            if (freeUnits == 0) continue;
            line.LineDiscountCents += freeUnits * line.UnitPriceCents;
            applied.Add(promo.Code);
        }

        // 1b. Category percent on the part of the line still being paid for.
        foreach (var promo in active.Where(p => p.Kind == PromotionKind.PercentOffCategory))
        {
            var hit = false;
            foreach (var line in lines.Where(l =>
                         categoryOf[l.Sku].Equals(promo.Category, StringComparison.OrdinalIgnoreCase)))
            {
                var remaining = line.LineSubtotalCents - line.LineDiscountCents;
                if (remaining <= 0) continue;
                line.LineDiscountCents += Money.PercentOf(remaining, promo.PercentBasisPoints);
                hit = true;
            }
            if (hit) applied.Add(promo.Code);
        }

        var subtotal = lines.Sum(l => l.LineSubtotalCents);
        var lineDiscount = lines.Sum(l => l.LineDiscountCents);
        var afterLines = subtotal - lineDiscount;

        // 2. Coupons: percent first, then fixed, in the order the customer entered them.
        var rejected = new List<string>();
        var orderDiscount = 0L;
        var couponPromos = cart.CouponCodes.Select(code => (
            Code: code,
            Promo: active.FirstOrDefault(p => p.RequiresCoupon &&
                p.Code.Equals(code, StringComparison.OrdinalIgnoreCase)))).ToList();

        foreach (var (code, promo) in couponPromos.Where(c => c.Promo is null))
            rejected.Add($"{code}: not a valid coupon");

        var usable = couponPromos.Where(c => c.Promo is not null).Select(c => c.Promo!)
            .OrderBy(p => p.Kind == PromotionKind.PercentOffOrder ? 0 : 1).ToList();
        foreach (var promo in usable)
        {
            if (afterLines < promo.MinSubtotalCents)
            {
                rejected.Add($"{promo.Code}: needs a subtotal of {Money.Format(promo.MinSubtotalCents)}");
                continue;
            }
            var remaining = afterLines - orderDiscount;
            var cut = promo.Kind == PromotionKind.PercentOffOrder
                ? Money.PercentOf(remaining, promo.PercentBasisPoints)
                : Math.Min(promo.FixedOffCents, remaining); // never discount below zero
            if (cut <= 0) { rejected.Add($"{promo.Code}: nothing left to discount"); continue; }
            orderDiscount += cut;
            applied.Add(promo.Code);
        }

        var taxable = afterLines - orderDiscount;

        // 3. Shipping.
        var shippingCents = shipping switch
        {
            ShippingMethod.Pickup => 0L,
            ShippingMethod.Express => ExpressShippingCents,
            _ => StandardShippingCents,
        };
        if (shipping == ShippingMethod.Standard)
        {
            var free = active.FirstOrDefault(p => p.Kind == PromotionKind.FreeShippingThreshold &&
                                                  taxable >= p.FreeShippingThresholdCents);
            if (free is not null) { shippingCents = 0; applied.Add(free.Code); }
        }

        // 4. Tax.
        var taxRate = TaxRateFor(taxRegion);
        var tax = Money.PercentOf(taxable, taxRate);

        return new Quote
        {
            Lines = lines,
            SubtotalCents = subtotal,
            LineDiscountCents = lineDiscount,
            OrderDiscountCents = orderDiscount,
            ShippingCents = shippingCents,
            TaxCents = tax,
            TaxRateBasisPoints = taxRate,
            AppliedPromotions = applied,
            RejectedCoupons = rejected,
        };
    }
}

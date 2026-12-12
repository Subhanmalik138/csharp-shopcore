using ShopCore.Core;

namespace ShopCore.Tests;

public class MoneyTests
{
    [Fact] public void PercentOfRoundsHalfUp() => Assert.Equal(1485, Money.PercentOf(9897, 1500));
    [Fact] public void PercentOfExact() => Assert.Equal(900, Money.PercentOf(8999, 1000)); // 899.9 -> 900
    [Fact] public void PercentOfZero() => Assert.Equal(0, Money.PercentOf(0, 1800));
    [Fact] public void FormatCents() => Assert.Equal("$90.85", Money.Format(9085));
    [Fact] public void FormatNegative() => Assert.Equal("-$1.05", Money.Format(-105));
    [Fact] public void ParsePrice() => Assert.Equal(1999, Money.Parse("19.99"));
    [Fact] public void ParseWholeDollars() => Assert.Equal(1200, Money.Parse("12"));
    [Fact] public void ParseOneDecimal() => Assert.Equal(1230, Money.Parse("$12.3"));
    [Fact] public void ParseRejectsGarbage() => Assert.Throws<FormatException>(() => Money.Parse("12.345"));
    [Fact] public void ParseRejectsText() => Assert.Throws<FormatException>(() => Money.Parse("free"));
}

public class CatalogTests
{
    private static Catalog Sample() => new(new[]
    {
        new Product { Sku = "KB-01", Name = "Keyboard", Category = "Electronics", PriceCents = 8999, StockOnHand = 10 },
        new Product { Sku = "MG-01", Name = "Mug", Category = "Kitchen", PriceCents = 1499, StockOnHand = 2 },
        new Product { Sku = "OLD-1", Name = "Discontinued", Category = "Kitchen", PriceCents = 100, StockOnHand = 5, Active = false },
    });

    [Fact]
    public void SearchMatchesNameCaseInsensitively()
    {
        var hits = Sample().Search("keyb");
        Assert.Single(hits);
        Assert.Equal("KB-01", hits[0].Sku);
    }

    [Fact]
    public void SearchHidesInactiveProducts() =>
        Assert.DoesNotContain(Sample().Search("kitchen"), p => p.Sku == "OLD-1");

    [Fact]
    public void UnknownSkuThrows() =>
        Assert.Throws<ShopException>(() => Sample().Get("NOPE"));

    [Fact]
    public void UpsertPreservesReservations()
    {
        var catalog = Sample();
        catalog.Get("KB-01").StockReserved = 3;
        catalog.Upsert(new Product
        {
            Sku = "kb-01", Name = "Keyboard v2", Category = "Electronics",
            PriceCents = 9499, StockOnHand = 10,
        });
        Assert.Equal(3, catalog.Get("KB-01").StockReserved);
        Assert.Equal(7, catalog.Get("KB-01").Available);
    }

    [Fact]
    public void UpsertCannotDropStockBelowReserved()
    {
        var catalog = Sample();
        catalog.Get("KB-01").StockReserved = 3;
        Assert.Throws<ShopException>(() => catalog.Upsert(new Product
        {
            Sku = "KB-01", Name = "Keyboard", Category = "Electronics",
            PriceCents = 8999, StockOnHand = 2,
        }));
    }

    [Fact]
    public void LowStockUsesAvailableNotOnHand()
    {
        var catalog = Sample();
        catalog.Get("KB-01").StockReserved = 9; // 10 on hand, 1 available
        var low = catalog.LowStock(2);
        Assert.Equal(new[] { "KB-01", "MG-01" }, low.Select(p => p.Sku).ToArray());
    }
}

public class CartTests
{
    [Fact]
    public void AddMergesSameSku()
    {
        var cart = new Cart { Id = "C1", CustomerId = "alice" };
        cart.Add("KB-01", 1);
        cart.Add("KB-01", 2);
        Assert.Single(cart.Lines);
        Assert.Equal(3, cart.Lines[0].Quantity);
    }

    [Fact]
    public void SetQuantityZeroRemovesLine()
    {
        var cart = new Cart { Id = "C1", CustomerId = "alice" };
        cart.Add("KB-01", 1);
        cart.SetQuantity("KB-01", 0);
        Assert.True(cart.IsEmpty);
    }

    [Fact]
    public void CouponAppliedOnceCaseInsensitively()
    {
        var cart = new Cart { Id = "C1", CustomerId = "alice" };
        Assert.True(cart.ApplyCoupon("welcome15"));
        Assert.False(cart.ApplyCoupon("WELCOME15"));
        Assert.Equal(new[] { "WELCOME15" }, cart.CouponCodes);
    }
}

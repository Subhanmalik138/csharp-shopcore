using ShopCore.Core;

namespace ShopCore.Tests;

public class CheckoutTests
{
    private sealed class Fixture
    {
        public Catalog Catalog = new(new[]
        {
            new Product { Sku = "KB-01", Name = "Keyboard", Category = "Electronics", PriceCents = 8999, StockOnHand = 3 },
            new Product { Sku = "MG-01", Name = "Mug", Category = "Kitchen", PriceCents = 1499, StockOnHand = 10 },
        });
        public DateTimeOffset Now = new(2026, 12, 12, 11, 0, 0, TimeSpan.Zero);
        public CheckoutService Checkout = null!;

        public Fixture(IPaymentGateway? gateway = null)
        {
            Checkout = new CheckoutService(Catalog, new PricingEngine(),
                gateway ?? new SandboxPaymentGateway(), clock: () => Now);
        }

        public Cart CartWith(string sku, int qty)
        {
            var cart = new Cart { Id = "C1", CustomerId = "alice" };
            cart.Add(sku, qty);
            return cart;
        }
    }

    private sealed class DecliningGateway : IPaymentGateway
    {
        public PaymentResult Charge(string c, long a, string k) => new(false, null, "insufficient funds");
        public PaymentResult Refund(string p, long a) => new(true, "ref_1", null);
    }

    [Fact]
    public void SuccessfulCheckoutPaysAndDropsStock()
    {
        var f = new Fixture();
        var order = f.Checkout.Checkout(f.CartWith("KB-01", 2), [], "OR", ShippingMethod.Pickup, "key-1");
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal(1, f.Catalog.Get("KB-01").StockOnHand);
        Assert.Equal(0, f.Catalog.Get("KB-01").StockReserved);
        Assert.NotNull(order.PaymentId);
    }

    [Fact]
    public void RetriedCheckoutWithSameKeyReturnsSameOrderAndChargesOnce()
    {
        var f = new Fixture();
        var first = f.Checkout.Checkout(f.CartWith("KB-01", 1), [], "OR", ShippingMethod.Pickup, "key-1");
        var retry = f.Checkout.Checkout(f.CartWith("KB-01", 1), [], "OR", ShippingMethod.Pickup, "key-1");
        Assert.Equal(first.Id, retry.Id);
        Assert.Single(f.Checkout.Orders);
        Assert.Equal(2, f.Catalog.Get("KB-01").StockOnHand); // decremented once, not twice
    }

    [Fact]
    public void CheckoutWithoutIdempotencyKeyIsRejected()
    {
        var f = new Fixture();
        Assert.Throws<ShopException>(() =>
            f.Checkout.Checkout(f.CartWith("KB-01", 1), [], "OR", ShippingMethod.Pickup, ""));
    }

    [Fact]
    public void InsufficientStockRejectsWholeCart()
    {
        var f = new Fixture();
        var cart = f.CartWith("MG-01", 1);
        cart.Add("KB-01", 4); // only 3 on hand
        Assert.Throws<ShopException>(() =>
            f.Checkout.Checkout(cart, [], "OR", ShippingMethod.Pickup, "key-1"));
        Assert.Empty(f.Checkout.Orders);
        Assert.Equal(10, f.Catalog.Get("MG-01").Available); // nothing was held
    }

    [Fact]
    public void DeclinedPaymentReleasesReservationAndKeepsNoOrder()
    {
        var f = new Fixture(new DecliningGateway());
        Assert.Throws<ShopException>(() =>
            f.Checkout.Checkout(f.CartWith("KB-01", 2), [], "OR", ShippingMethod.Pickup, "key-1"));
        Assert.Empty(f.Checkout.Orders);
        Assert.Equal(3, f.Catalog.Get("KB-01").Available);
        Assert.Empty(f.Checkout.Reservations);
    }

    [Fact]
    public void ExpiredReservationsReleaseStock()
    {
        var f = new Fixture();
        // Simulate an abandoned checkout's hold.
        f.Catalog.Get("KB-01").StockReserved = 3;
        f.Checkout.Reservations.Add(new Reservation
        {
            Id = "RES-old", OrderId = "ORD-old",
            Lines = [new CartLine { Sku = "KB-01", Quantity = 3 }],
            ExpiresAt = f.Now.AddMinutes(-1),
        });
        Assert.Equal(1, f.Checkout.SweepExpiredReservations());
        Assert.Equal(3, f.Catalog.Get("KB-01").Available);
    }

    [Fact]
    public void OrderSnapshotsPriceAtPurchaseTime()
    {
        var f = new Fixture();
        var order = f.Checkout.Checkout(f.CartWith("KB-01", 1), [], "OR", ShippingMethod.Pickup, "key-1");
        f.Catalog.Upsert(new Product
        {
            Sku = "KB-01", Name = "Keyboard", Category = "Electronics",
            PriceCents = 12999, StockOnHand = 2,
        });
        Assert.Equal(8999, order.Lines[0].UnitPriceCents);
        Assert.Equal(8999, order.TotalCents);
    }

    [Fact]
    public void LifecycleWalksTheHappyPath()
    {
        var f = new Fixture();
        var order = f.Checkout.Checkout(f.CartWith("MG-01", 1), [], "OR", ShippingMethod.Pickup, "key-1");
        f.Checkout.Advance(order.Id, OrderStatus.Fulfilled);
        f.Checkout.Advance(order.Id, OrderStatus.Shipped);
        f.Checkout.Advance(order.Id, OrderStatus.Delivered);
        Assert.Equal(OrderStatus.Delivered, order.Status);
        Assert.Equal(5, order.History.Count); // pending, paid, fulfilled, shipped, delivered
    }

    [Fact]
    public void IllegalTransitionNamesLegalMoves()
    {
        var f = new Fixture();
        var order = f.Checkout.Checkout(f.CartWith("MG-01", 1), [], "OR", ShippingMethod.Pickup, "key-1");
        var ex = Assert.Throws<ShopException>(() => f.Checkout.Advance(order.Id, OrderStatus.Delivered));
        Assert.Contains("Fulfilled", ex.Message);
    }

    [Fact]
    public void CancelRestocksAndRefunds()
    {
        var f = new Fixture();
        var order = f.Checkout.Checkout(f.CartWith("KB-01", 2), [], "OR", ShippingMethod.Pickup, "key-1");
        f.Checkout.Cancel(order.Id);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(3, f.Catalog.Get("KB-01").StockOnHand);
    }

    [Fact]
    public void ShippedOrderCannotBeCancelled()
    {
        var f = new Fixture();
        var order = f.Checkout.Checkout(f.CartWith("MG-01", 1), [], "OR", ShippingMethod.Pickup, "key-1");
        f.Checkout.Advance(order.Id, OrderStatus.Fulfilled);
        f.Checkout.Advance(order.Id, OrderStatus.Shipped);
        Assert.Throws<ShopException>(() => f.Checkout.Cancel(order.Id));
    }

    [Fact]
    public void RefundWithoutRestockKeepsStockDown()
    {
        var f = new Fixture();
        var order = f.Checkout.Checkout(f.CartWith("KB-01", 1), [], "OR", ShippingMethod.Pickup, "key-1");
        f.Checkout.Refund(order.Id, restock: false); // damaged return
        Assert.Equal(OrderStatus.Refunded, order.Status);
        Assert.Equal(2, f.Catalog.Get("KB-01").StockOnHand);
    }
}

public class StoreAndReportTests
{
    [Fact]
    public void StateRoundTripsThroughJson()
    {
        var dir = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"shopcore-test-{Guid.NewGuid():N}"));
        try
        {
            var store = new JsonShopStore(Path.Combine(dir.FullName, "data.json"));
            var state = new ShopState
            {
                Products = [new Product { Sku = "KB-01", Name = "Keyboard", Category = "Electronics", PriceCents = 8999, StockOnHand = 3 }],
                Promotions = [Promotion.CouponPercent("WELCOME15", 15, 5000)],
                Orders =
                [
                    new Order
                    {
                        Id = "ORD-00001", CustomerId = "alice", IdempotencyKey = "k1",
                        Status = OrderStatus.Shipped, TotalCents = 9085,
                        CreatedAt = new DateTimeOffset(2026, 12, 12, 11, 0, 0, TimeSpan.Zero),
                    },
                ],
            };
            store.Save(state);
            var loaded = store.Load();
            Assert.Equal("KB-01", loaded.Products[0].Sku);
            Assert.Equal(PromotionKind.PercentOffOrder, loaded.Promotions[0].Kind);
            Assert.Equal(OrderStatus.Shipped, loaded.Orders[0].Status);
            Assert.Empty(Directory.GetFiles(dir.FullName, "*.tmp")); // no temp litter
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void CorruptDataFileIsAReadableError()
    {
        var path = Path.Combine(Path.GetTempPath(), $"shopcore-bad-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{not json");
        try
        {
            var ex = Assert.Throws<ShopException>(() => new JsonShopStore(path).Load());
            Assert.Contains("corrupt", ex.Message);
        }
        finally { File.Delete(path); }
    }

    private static Order Order(string id, OrderStatus status, long total, string day, params OrderLine[] lines) => new()
    {
        Id = id, CustomerId = "alice", IdempotencyKey = id, Status = status,
        TotalCents = total, SubtotalCents = total, Lines = lines.ToList(),
        CreatedAt = DateTimeOffset.Parse($"{day}T10:00:00Z"),
    };

    [Fact]
    public void ReportsExcludeCancelledAndRefundedFromRevenue()
    {
        var orders = new[]
        {
            Order("ORD-1", OrderStatus.Delivered, 10_000, "2026-12-11"),
            Order("ORD-2", OrderStatus.Refunded, 5_000, "2026-12-11"),
            Order("ORD-3", OrderStatus.Cancelled, 7_000, "2026-12-12"),
            Order("ORD-4", OrderStatus.Paid, 3_000, "2026-12-12"),
        };
        Assert.Equal(13_000, Reports.TotalRevenueCents(orders));
        var byDay = Reports.RevenueByDay(orders);
        Assert.Equal(2, byDay.Count);
        Assert.Equal(10_000, byDay[0].RevenueCents);
        Assert.Equal(6_500, Reports.AverageOrderCents(orders));
    }

    [Fact]
    public void TopProductsRankByRevenueAfterLineDiscounts()
    {
        var orders = new[]
        {
            Order("ORD-1", OrderStatus.Paid, 0, "2026-12-12",
                new OrderLine { Sku = "KB-01", Name = "Keyboard", Quantity = 1, UnitPriceCents = 8999, LineDiscountCents = 900 },
                new OrderLine { Sku = "PN-01", Name = "Pens", Quantity = 3, UnitPriceCents = 899, LineDiscountCents = 899 }),
        };
        var top = Reports.TopProducts(orders);
        Assert.Equal("KB-01", top[0].Sku);
        Assert.Equal(8099, top[0].RevenueCents);
        Assert.Equal(1798, top[1].RevenueCents);
    }
}

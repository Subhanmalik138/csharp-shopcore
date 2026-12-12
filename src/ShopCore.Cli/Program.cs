using ShopCore.Core;

// ShopCore CLI — a thin shell over ShopCore.Core. All state lives in one
// JSON file (--data, default ./shopdata.json); every mutating command
// loads, acts, and saves atomically.

var argsList = args.ToList();
string Take(string flag, string fallback)
{
    var i = argsList.IndexOf(flag);
    if (i < 0) return fallback;
    var value = i + 1 < argsList.Count ? argsList[i + 1] : throw new ShopException($"{flag} needs a value");
    argsList.RemoveRange(i, 2);
    return value;
}

try
{
    var dataPath = Take("--data", "shopdata.json");
    var store = new JsonShopStore(dataPath);
    var state = store.Load();
    var catalog = new Catalog(state.Products);
    var checkout = new CheckoutService(catalog, new PricingEngine(), new SandboxPaymentGateway(),
        state.Orders, state.Reservations);

    void Save()
    {
        state.Products = catalog.Products.OrderBy(p => p.Sku).ToList();
        state.Orders = checkout.Orders;
        state.Reservations = checkout.Reservations;
        store.Save(state);
    }

    Cart GetCart(string id) => state.Carts.FirstOrDefault(c => c.Id == id)
        ?? throw new ShopException($"unknown cart: {id} (create one with: cart create <customer>)");

    var cmd = argsList.Count > 0 ? argsList[0] : "help";
    var rest = argsList.Skip(1).ToList();

    switch (cmd)
    {
        case "seed":
            Seed(state, catalog);
            Save();
            Console.WriteLine($"Seeded {catalog.Products.Count} products and {state.Promotions.Count} promotions into {dataPath}.");
            break;

        case "product":
            switch (rest.ElementAtOrDefault(0))
            {
                case "add":
                {
                    // product add SKU "Name" Category 19.99 100
                    var p = catalog.Upsert(new Product
                    {
                        Sku = Need(rest, 1, "sku"), Name = Need(rest, 2, "name"),
                        Category = Need(rest, 3, "category"),
                        PriceCents = Money.Parse(Need(rest, 4, "price")),
                        StockOnHand = int.Parse(Need(rest, 5, "stock")),
                    });
                    Save();
                    Console.WriteLine($"{p.Sku}  {p.Name}  {Money.Format(p.PriceCents)}  stock {p.StockOnHand}");
                    break;
                }
                case "list":
                {
                    var query = rest.ElementAtOrDefault(1);
                    foreach (var p in catalog.Search(query))
                        Console.WriteLine($"{p.Sku,-12} {p.Name,-28} {p.Category,-12} {Money.Format(p.PriceCents),8}  available {p.Available}");
                    break;
                }
                case "low-stock":
                    foreach (var p in catalog.LowStock(int.Parse(rest.ElementAtOrDefault(1) ?? "5")))
                        Console.WriteLine($"{p.Sku,-12} {p.Name,-28} available {p.Available}");
                    break;
                default: throw new ShopException("usage: product add|list|low-stock");
            }
            break;

        case "cart":
            switch (rest.ElementAtOrDefault(0))
            {
                case "create":
                {
                    var cart = new Cart
                    {
                        Id = $"CART-{state.Carts.Count + 1:D4}",
                        CustomerId = Need(rest, 1, "customer"),
                    };
                    state.Carts.Add(cart);
                    Save();
                    Console.WriteLine(cart.Id);
                    break;
                }
                case "add":
                {
                    var cart = GetCart(Need(rest, 1, "cart id"));
                    var sku = Need(rest, 2, "sku");
                    catalog.Get(sku); // fail early on a typo, not at checkout
                    cart.Add(sku.ToUpperInvariant(), int.Parse(rest.ElementAtOrDefault(3) ?? "1"));
                    Save();
                    Console.WriteLine($"{cart.Id}: {string.Join(", ", cart.Lines.Select(l => $"{l.Sku} x{l.Quantity}"))}");
                    break;
                }
                case "coupon":
                {
                    var cart = GetCart(Need(rest, 1, "cart id"));
                    Console.WriteLine(cart.ApplyCoupon(Need(rest, 2, "code")) ? "coupon applied" : "coupon already on cart");
                    Save();
                    break;
                }
                case "quote":
                {
                    var cart = GetCart(Need(rest, 1, "cart id"));
                    var quote = new PricingEngine().Quote(cart, catalog, state.Promotions,
                        rest.ElementAtOrDefault(2) ?? "CA", ParseShipping(rest.ElementAtOrDefault(3)));
                    PrintQuote(quote);
                    break;
                }
                default: throw new ShopException("usage: cart create|add|coupon|quote");
            }
            break;

        case "checkout":
        {
            // checkout CART-0001 --region NY --shipping express --key <idempotency-key>
            var cart = GetCart(Need(rest, 0, "cart id"));
            var region = Option(rest, "--region") ?? "CA";
            var shipping = ParseShipping(Option(rest, "--shipping"));
            var key = Option(rest, "--key") ?? Guid.NewGuid().ToString("N");
            var order = checkout.Checkout(cart, state.Promotions, region, shipping, key);
            state.Carts.Remove(cart);
            Save();
            Console.WriteLine($"Order {order.Id}  {order.Status}  total {Money.Format(order.TotalCents)}  payment {order.PaymentId}");
            break;
        }

        case "order":
            switch (rest.ElementAtOrDefault(0))
            {
                case "list":
                    foreach (var o in checkout.Orders.OrderBy(o => o.Id))
                        Console.WriteLine($"{o.Id}  {o.CustomerId,-14} {o.Status,-15} {Money.Format(o.TotalCents),9}  {o.CreatedAt:yyyy-MM-dd HH:mm}");
                    break;
                case "show":
                {
                    var o = checkout.GetOrder(Need(rest, 1, "order id"));
                    Console.WriteLine($"{o.Id}  customer {o.CustomerId}  {o.Status}  placed {o.CreatedAt:u}");
                    foreach (var l in o.Lines)
                        Console.WriteLine($"  {l.Sku,-12} {l.Name,-28} x{l.Quantity}  {Money.Format(l.UnitPriceCents)}" +
                                          (l.LineDiscountCents > 0 ? $"  (-{Money.Format(l.LineDiscountCents)})" : ""));
                    Console.WriteLine($"  subtotal {Money.Format(o.SubtotalCents)}  discounts -{Money.Format(o.DiscountCents)}" +
                                      $"  shipping {Money.Format(o.ShippingCents)}  tax {Money.Format(o.TaxCents)}  total {Money.Format(o.TotalCents)}");
                    foreach (var e in o.History) Console.WriteLine($"  [{e.At:HH:mm:ss}] {e.Status} {e.Note}");
                    break;
                }
                case "advance":
                {
                    var o = checkout.Advance(Need(rest, 1, "order id"),
                        Enum.Parse<OrderStatus>(Need(rest, 2, "status"), ignoreCase: true));
                    Save();
                    Console.WriteLine($"{o.Id} -> {o.Status}");
                    break;
                }
                case "cancel":
                {
                    var o = checkout.Cancel(Need(rest, 1, "order id"));
                    Save();
                    Console.WriteLine($"{o.Id} -> {o.Status} (restocked, refund issued if paid)");
                    break;
                }
                case "refund":
                {
                    var o = checkout.Refund(Need(rest, 1, "order id"), restock: !rest.Contains("--no-restock"));
                    Save();
                    Console.WriteLine($"{o.Id} -> {o.Status}");
                    break;
                }
                default: throw new ShopException("usage: order list|show|advance|cancel|refund");
            }
            break;

        case "report":
            Console.WriteLine($"Revenue (paid, not refunded): {Money.Format(Reports.TotalRevenueCents(checkout.Orders))}" +
                              $"  average order {Money.Format(Reports.AverageOrderCents(checkout.Orders))}" +
                              $"  discount rate {Reports.DiscountRateBasisPoints(checkout.Orders) / 100.0:F1}%");
            foreach (var d in Reports.RevenueByDay(checkout.Orders))
                Console.WriteLine($"  {d.Day}  {d.Orders} orders  {Money.Format(d.RevenueCents)}");
            Console.WriteLine("Top products:");
            foreach (var p in Reports.TopProducts(checkout.Orders))
                Console.WriteLine($"  {p.Sku,-12} {p.Name,-28} {p.Units} units  {Money.Format(p.RevenueCents)}");
            Console.WriteLine("Orders by status: " +
                string.Join(", ", Reports.OrdersByStatus(checkout.Orders).Select(kv => $"{kv.Key}={kv.Value}")));
            break;

        case "help" or "--help" or "-h":
            Console.WriteLine("""
                ShopCore — e-commerce checkout engine

                  shopcore seed
                  shopcore product add SKU "Name" Category 19.99 100
                  shopcore product list [query] | product low-stock [threshold]
                  shopcore cart create <customer>
                  shopcore cart add <cart> <sku> [qty]
                  shopcore cart coupon <cart> <code>
                  shopcore cart quote <cart> [region] [standard|express|pickup]
                  shopcore checkout <cart> [--region NY] [--shipping express] [--key <idempotency-key>]
                  shopcore order list | order show <id> | order advance <id> <status>
                  shopcore order cancel <id> | order refund <id> [--no-restock]
                  shopcore report
                  global: --data <file>   (default shopdata.json)
                """);
            break;

        default:
            throw new ShopException($"unknown command: {cmd} (try: help)");
    }
}
catch (ShopException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}
return 0;

static string Need(List<string> rest, int index, string what) =>
    rest.ElementAtOrDefault(index) ?? throw new ShopException($"missing {what}");

static string? Option(List<string> rest, string flag)
{
    var i = rest.IndexOf(flag);
    return i >= 0 && i + 1 < rest.Count ? rest[i + 1] : null;
}

static ShippingMethod ParseShipping(string? text) => (text ?? "standard").ToLowerInvariant() switch
{
    "standard" => ShippingMethod.Standard,
    "express" => ShippingMethod.Express,
    "pickup" => ShippingMethod.Pickup,
    var other => throw new ShopException($"unknown shipping method: {other}"),
};

static void PrintQuote(Quote q)
{
    foreach (var l in q.Lines)
        Console.WriteLine($"  {l.Sku,-12} {l.Name,-28} x{l.Quantity}  {Money.Format(l.LineSubtotalCents),8}" +
                          (l.LineDiscountCents > 0 ? $"  (-{Money.Format(l.LineDiscountCents)})" : ""));
    Console.WriteLine($"  subtotal {Money.Format(q.SubtotalCents)}  discounts -{Money.Format(q.DiscountCents)}" +
                      $"  shipping {Money.Format(q.ShippingCents)}  tax {Money.Format(q.TaxCents)} ({q.TaxRateBasisPoints / 100.0:F2}%)");
    Console.WriteLine($"  TOTAL {Money.Format(q.TotalCents)}");
    if (q.AppliedPromotions.Count > 0) Console.WriteLine($"  applied: {string.Join(", ", q.AppliedPromotions)}");
    foreach (var r in q.RejectedCoupons) Console.WriteLine($"  rejected coupon: {r}");
}

static void Seed(ShopState state, Catalog catalog)
{
    (string Sku, string Name, string Category, long Price, int Stock)[] products =
    [
        ("KB-01", "Mechanical Keyboard", "Electronics", 8_999, 40),
        ("MS-01", "Wireless Mouse", "Electronics", 4_999, 120),
        ("MN-27", "27-inch Monitor", "Electronics", 24_999, 15),
        ("CH-01", "Ergonomic Chair", "Furniture", 19_999, 8),
        ("DK-01", "Standing Desk", "Furniture", 39_999, 5),
        ("NB-A5", "Notebook A5 (3-pack)", "Stationery", 1_299, 300),
        ("PN-01", "Gel Pens (12-pack)", "Stationery", 899, 500),
        ("MG-01", "Ceramic Mug", "Kitchen", 1_499, 80),
    ];
    foreach (var p in products)
        catalog.Upsert(new Product
        {
            Sku = p.Sku, Name = p.Name, Category = p.Category,
            PriceCents = p.Price, StockOnHand = p.Stock,
        });
    state.Promotions =
    [
        Promotion.CategoryPercent("ELECTRONICS-10", "Electronics", 10),
        Promotion.BuyXGetY("PENS-B2G1", "PN-01", buy: 2, free: 1),
        Promotion.CouponPercent("WELCOME15", 15, minSubtotalCents: 5_000),
        Promotion.CouponFixed("SAVE10", 1_000, minSubtotalCents: 10_000),
        Promotion.FreeShippingOver("FREE-SHIP-75", 7_500),
    ];
}

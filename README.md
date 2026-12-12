# ShopCore

An e-commerce checkout engine in C# (.NET 8, zero runtime dependencies):
catalog and stock, carts, a promotions/tax/shipping pricing pipeline,
inventory reservations, idempotent checkout behind a payment-gateway seam,
an order lifecycle state machine, atomic JSON persistence, and sales
reports — with a CLI that drives all of it.

## Why

"Add to cart, apply coupon, pay" sounds trivial until the details bite:
a coupon applied before vs. after a category discount changes the total,
two customers can both buy the last unit, a double-clicked Pay button can
charge twice, and editing a price tomorrow must not rewrite yesterday's
orders. ShopCore is those details, implemented deliberately and tested.

## Design decisions

- **Money is integer cents, always.** No `double` or `decimal` ever holds a
  price. The one place fractions appear — percentages — goes through a
  single half-up rounding rule (`Money.PercentOf`), so every total is
  reproducible to the cent.
- **Pricing is a fixed pipeline, not emergent behaviour.** Line discounts
  first (buy-X-get-Y, then category percent on what remains), then order
  coupons (percent before fixed, minimum-subtotal gates checked against the
  post-line-discount subtotal), then shipping (free-standard threshold
  checked *after* discounts), then tax on discounted merchandise. A coupon
  that does not apply comes back in `Quote.RejectedCoupons` with a reason
  instead of silently doing nothing.
- **Checkout reserves before it charges.** Units move from *available* to
  *reserved* (all-or-nothing across lines), the payment gateway is charged,
  and only then does the hold convert to a sale. A decline releases the
  reservation; an abandoned checkout's hold expires after 15 minutes
  (injected clock, so expiry is testable without sleeping).
- **Idempotency keys are mandatory.** A retried checkout with the same key
  returns the original order — no second charge, no second stock decrement.
- **Orders snapshot names and prices.** The catalog can change freely;
  placed orders never do. The lifecycle (`PendingPayment → Paid → Fulfilled
  → Shipped → Delivered`, plus `Cancelled`/`Refunded`) is one transition
  table, and an illegal move fails naming the legal ones.
- **Persistence is one JSON document, replaced atomically** (temp file +
  rename in the same directory), so a crash mid-save leaves the old file or
  the new one, never a torn half-document. Reports exclude cancelled and
  refunded orders from revenue, so the numbers match the bank account.
- **Payments sit behind `IPaymentGateway`.** The bundled sandbox gateway
  approves everything except totals ending in .13, which decline — enough
  to exercise the failure path offline. A real PSP plugs into the same seam;
  card details never enter this codebase.

## Run it

```bash
dotnet run --project src/ShopCore.Cli -- seed
dotnet run --project src/ShopCore.Cli -- product list
dotnet run --project src/ShopCore.Cli -- cart create alice          # -> CART-0001
dotnet run --project src/ShopCore.Cli -- cart add CART-0001 KB-01 1
dotnet run --project src/ShopCore.Cli -- cart add CART-0001 PN-01 3 # buy-2-get-1 pens
dotnet run --project src/ShopCore.Cli -- cart coupon CART-0001 WELCOME15
dotnet run --project src/ShopCore.Cli -- cart quote CART-0001 NY standard
dotnet run --project src/ShopCore.Cli -- checkout CART-0001 --region NY --key demo-1
dotnet run --project src/ShopCore.Cli -- order show ORD-00001
dotnet run --project src/ShopCore.Cli -- order advance ORD-00001 Fulfilled
dotnet run --project src/ShopCore.Cli -- report
```

State lives in `./shopdata.json` (override with `--data <file>`).
`shopcore help` lists every command. The seeded shop has 8 products and 5
promotions (10% off Electronics, buy-2-get-1 pens, `WELCOME15`, `SAVE10`,
free standard shipping over $75). Tax regions: CA, NY, TX, WA, OR, PK.

Example quote from the walkthrough above:

```
  KB-01        Mechanical Keyboard          x1    $89.99  (-$9.00)
  PN-01        Gel Pens (12-pack)           x3    $26.97  (-$8.99)
  subtotal $116.96  discounts -$32.84  shipping $0.00  tax $6.73 (8.00%)
  TOTAL $90.85
  applied: PENS-B2G1, ELECTRONICS-10, WELCOME15, FREE-SHIP-75
```

## Tests

```bash
dotnet test
```

48 xUnit tests cover money rounding/parsing, catalog search and
reservation-safe upserts, the full pricing pipeline (promotion ordering,
coupon gates and rejection reasons, free-shipping threshold timing,
tax-region errors), checkout (idempotent retry, all-or-nothing stock,
decline releases the hold, reservation expiry, price snapshots, lifecycle
guards, cancel/refund restocking), JSON round-trip with no temp litter, and
revenue reports excluding cancelled/refunded orders.

## Layout

```
src/ShopCore.Core/   Money, Catalog, Cart, Promotions, PricingEngine,
                     CheckoutService, Orders, JsonShopStore, Reports
src/ShopCore.Cli/    thin CLI over the core (seed/product/cart/checkout/order/report)
tests/ShopCore.Tests/ xUnit tests
```

## Tech stack

C# / .NET 8, `System.Text.Json`, xUnit. No runtime packages.

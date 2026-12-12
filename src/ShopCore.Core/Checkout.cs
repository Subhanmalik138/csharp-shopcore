namespace ShopCore.Core;

public sealed record PaymentResult(bool Approved, string? PaymentId, string? DeclineReason);

/// <summary>
/// The seam a real PSP (Stripe, Adyen, ...) plugs into. Checkout only knows
/// approve/decline; card details never enter this codebase.
/// </summary>
public interface IPaymentGateway
{
    PaymentResult Charge(string customerId, long amountCents, string idempotencyKey);
    PaymentResult Refund(string paymentId, long amountCents);
}

/// <summary>
/// Deterministic stand-in for demos and tests: approves everything except
/// amounts ending in 13 cents, which decline — enough to exercise the
/// failure path without a network.
/// </summary>
public sealed class SandboxPaymentGateway : IPaymentGateway
{
    private int _seq;
    public PaymentResult Charge(string customerId, long amountCents, string idempotencyKey) =>
        amountCents % 100 == 13
            ? new PaymentResult(false, null, "card declined (sandbox rule: totals ending in .13)")
            : new PaymentResult(true, $"pay_{++_seq:D6}", null);

    public PaymentResult Refund(string paymentId, long amountCents) =>
        new(true, $"ref_{++_seq:D6}", null);
}

/// <summary>
/// Checkout, in the only safe order:
///
///   1. Idempotency check — a retried request (double click, network retry)
///      returns the original order instead of charging twice.
///   2. Reserve stock — units move from available to reserved, so two
///      customers cannot both buy the last one. The reservation expires,
///      so an abandoned checkout cannot lock stock forever.
///   3. Charge. On decline the reservation is released and no order is kept.
///   4. On approval the reservation converts to a sale (on-hand drops).
///
/// The clock is injected so expiry is testable without sleeping.
/// </summary>
public sealed class CheckoutService
{
    private readonly Catalog _catalog;
    private readonly PricingEngine _pricing;
    private readonly IPaymentGateway _payments;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _reservationTtl;
    private int _orderSeq;

    public List<Order> Orders { get; }
    public List<Reservation> Reservations { get; }

    public CheckoutService(Catalog catalog, PricingEngine pricing, IPaymentGateway payments,
        List<Order>? orders = null, List<Reservation>? reservations = null,
        Func<DateTimeOffset>? clock = null, TimeSpan? reservationTtl = null)
    {
        _catalog = catalog;
        _pricing = pricing;
        _payments = payments;
        Orders = orders ?? new List<Order>();
        Reservations = reservations ?? new List<Reservation>();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _reservationTtl = reservationTtl ?? TimeSpan.FromMinutes(15);
        _orderSeq = Orders.Count;
    }

    public Order Checkout(Cart cart, IReadOnlyList<Promotion> promotions, string taxRegion,
        ShippingMethod shipping, string idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new ShopException("an idempotency key is required for checkout");

        var existing = Orders.FirstOrDefault(o => o.IdempotencyKey == idempotencyKey);
        if (existing is not null) return existing;

        SweepExpiredReservations();
        var quote = _pricing.Quote(cart, _catalog, promotions, taxRegion, shipping);

        // Reserve all-or-nothing: check every line before holding any.
        foreach (var line in cart.Lines)
        {
            var product = _catalog.Get(line.Sku);
            if (product.Available < line.Quantity)
                throw new ShopException(
                    $"insufficient stock for {product.Sku}: {product.Available} available, {line.Quantity} requested");
        }

        var order = new Order
        {
            Id = $"ORD-{++_orderSeq:D5}",
            CustomerId = cart.CustomerId,
            IdempotencyKey = idempotencyKey,
            Lines = quote.Lines.Select(l => new OrderLine
            {
                Sku = l.Sku, Name = l.Name, Quantity = l.Quantity,
                UnitPriceCents = l.UnitPriceCents, LineDiscountCents = l.LineDiscountCents,
            }).ToList(),
            SubtotalCents = quote.SubtotalCents,
            DiscountCents = quote.DiscountCents,
            ShippingCents = quote.ShippingCents,
            TaxCents = quote.TaxCents,
            TotalCents = quote.TotalCents,
            TaxRegion = taxRegion.ToUpperInvariant(),
            ShippingMethod = shipping.ToString(),
            AppliedPromotions = quote.AppliedPromotions,
            CreatedAt = _clock(),
        };
        order.History.Add(new OrderEvent { Status = nameof(OrderStatus.PendingPayment), At = _clock() });

        var reservation = new Reservation
        {
            Id = $"RES-{order.Id}",
            OrderId = order.Id,
            Lines = cart.Lines.Select(l => new CartLine { Sku = l.Sku, Quantity = l.Quantity }).ToList(),
            ExpiresAt = _clock() + _reservationTtl,
        };
        foreach (var line in reservation.Lines) _catalog.Get(line.Sku).StockReserved += line.Quantity;
        Reservations.Add(reservation);

        var payment = _payments.Charge(cart.CustomerId, quote.TotalCents, idempotencyKey);
        if (!payment.Approved)
        {
            ReleaseReservation(reservation);
            throw new ShopException($"payment declined: {payment.DeclineReason}");
        }

        // Approved: the hold becomes a sale.
        foreach (var line in reservation.Lines)
        {
            var product = _catalog.Get(line.Sku);
            product.StockReserved -= line.Quantity;
            product.StockOnHand -= line.Quantity;
        }
        Reservations.Remove(reservation);

        order.PaymentId = payment.PaymentId;
        order.MoveTo(OrderStatus.Paid, _clock(), $"payment {payment.PaymentId}");
        Orders.Add(order);
        return order;
    }

    public Order GetOrder(string orderId) =>
        Orders.FirstOrDefault(o => o.Id.Equals(orderId, StringComparison.OrdinalIgnoreCase))
        ?? throw new ShopException($"unknown order: {orderId}");

    public Order Advance(string orderId, OrderStatus next, string? note = null)
    {
        var order = GetOrder(orderId);
        order.MoveTo(next, _clock(), note);
        return order;
    }

    /// <summary>Cancels an unshipped order and puts its units back on the shelf.</summary>
    public Order Cancel(string orderId)
    {
        var order = GetOrder(orderId);
        var wasPaid = order.Status == OrderStatus.Paid;
        order.MoveTo(OrderStatus.Cancelled, _clock(), wasPaid ? "cancelled, refund issued" : "cancelled");
        Restock(order);
        if (wasPaid && order.PaymentId is not null) _payments.Refund(order.PaymentId, order.TotalCents);
        return order;
    }

    /// <summary>Refunds a paid order. <paramref name="restock"/> is false for damaged returns.</summary>
    public Order Refund(string orderId, bool restock = true)
    {
        var order = GetOrder(orderId);
        order.MoveTo(OrderStatus.Refunded, _clock(), restock ? "refund, restocked" : "refund, not restocked");
        if (restock) Restock(order);
        if (order.PaymentId is not null) _payments.Refund(order.PaymentId, order.TotalCents);
        return order;
    }

    private void Restock(Order order)
    {
        foreach (var line in order.Lines)
            if (_catalog.TryGet(line.Sku, out var product)) product.StockOnHand += line.Quantity;
    }

    private void ReleaseReservation(Reservation reservation)
    {
        foreach (var line in reservation.Lines)
            if (_catalog.TryGet(line.Sku, out var product))
                product.StockReserved = Math.Max(0, product.StockReserved - line.Quantity);
        Reservations.Remove(reservation);
    }

    /// <summary>Releases holds whose checkout never completed. Returns how many expired.</summary>
    public int SweepExpiredReservations()
    {
        var now = _clock();
        var expired = Reservations.Where(r => r.ExpiresAt <= now).ToList();
        foreach (var r in expired) ReleaseReservation(r);
        return expired.Count;
    }
}

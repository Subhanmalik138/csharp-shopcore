namespace ShopCore.Core;

public enum OrderStatus
{
    PendingPayment, Paid, Fulfilled, Shipped, Delivered, Cancelled, Refunded,
}

public sealed class OrderLine
{
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public int Quantity { get; set; }
    public long UnitPriceCents { get; set; }
    public long LineDiscountCents { get; set; }
}

public sealed class OrderEvent
{
    public required string Status { get; set; }
    public DateTimeOffset At { get; set; }
    public string? Note { get; set; }
}

/// <summary>
/// A placed order. Line names and prices are snapshots: editing the catalog
/// tomorrow must not rewrite what a customer paid yesterday.
/// </summary>
public sealed class Order
{
    public required string Id { get; set; }
    public required string CustomerId { get; set; }
    public required string IdempotencyKey { get; set; }
    public List<OrderLine> Lines { get; set; } = new();
    public long SubtotalCents { get; set; }
    public long DiscountCents { get; set; }
    public long ShippingCents { get; set; }
    public long TaxCents { get; set; }
    public long TotalCents { get; set; }
    public string TaxRegion { get; set; } = "";
    public string ShippingMethod { get; set; } = "";
    public List<string> AppliedPromotions { get; set; } = new();
    public OrderStatus Status { get; set; } = OrderStatus.PendingPayment;
    public string? PaymentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<OrderEvent> History { get; set; } = new();

    /// <summary>
    /// The lifecycle as a table, not scattered ifs: every legal move is
    /// visible in one place, and anything not listed is rejected with the
    /// moves that are legal, which is what an operator actually needs.
    /// </summary>
    private static readonly Dictionary<OrderStatus, OrderStatus[]> LegalMoves = new()
    {
        [OrderStatus.PendingPayment] = [OrderStatus.Paid, OrderStatus.Cancelled],
        [OrderStatus.Paid] = [OrderStatus.Fulfilled, OrderStatus.Cancelled, OrderStatus.Refunded],
        [OrderStatus.Fulfilled] = [OrderStatus.Shipped, OrderStatus.Refunded],
        [OrderStatus.Shipped] = [OrderStatus.Delivered, OrderStatus.Refunded],
        [OrderStatus.Delivered] = [OrderStatus.Refunded],
        [OrderStatus.Cancelled] = [],
        [OrderStatus.Refunded] = [],
    };

    public bool CanMoveTo(OrderStatus next) => LegalMoves[Status].Contains(next);

    public void MoveTo(OrderStatus next, DateTimeOffset at, string? note = null)
    {
        if (!CanMoveTo(next))
        {
            var legal = LegalMoves[Status].Length == 0
                ? "no further moves (terminal state)"
                : string.Join(", ", LegalMoves[Status]);
            throw new ShopException($"order {Id} cannot go {Status} -> {next}; legal moves: {legal}");
        }
        Status = next;
        History.Add(new OrderEvent { Status = next.ToString(), At = at, Note = note });
    }
}

/// <summary>Units held for an unpaid checkout until <see cref="ExpiresAt"/>.</summary>
public sealed class Reservation
{
    public required string Id { get; set; }
    public required string OrderId { get; set; }
    public List<CartLine> Lines { get; set; } = new();
    public DateTimeOffset ExpiresAt { get; set; }
}

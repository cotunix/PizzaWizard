namespace PizzaWizard.Models.Orders;

public class Order
{
    public Guid Id { get; set; }

    public OrderStatus Status { get; set; } = OrderStatus.NotStarted;

    /// <summary>
    /// Client-generated key sent with the submit request. A retried submit with the same key
    /// returns the existing order instead of creating a duplicate. Unique index.
    /// </summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>Hash of the original submit body, to reject reuse of a key with a different order.</summary>
    public string? IdempotencyRequestHash { get; set; }

    /// <summary>
    /// Optimistic concurrency token. Bump it on every write so a customer cancel and a kitchen
    /// "start" racing on the same order can't both succeed.
    /// </summary>
    public int Version { get; set; }

    public List<OrderLineItem> LineItems { get; set; } = [];

    public List<OrderPromoCode> PromoCodes { get; set; } = [];

    public TipType TipType { get; set; } = TipType.None;

    /// <summary>Dollars or percent depending on <see cref="TipType"/>. Ignored when TipType is None.</summary>
    public decimal TipValue { get; set; }

    // Server-computed price snapshot, in whole cents. Written whenever the order is created or
    // updated, so the stored total is what the restaurant charges even if the menu changes later.
    public long SubtotalCents { get; set; }
    public long DiscountCents { get; set; }
    public long TaxCents { get; set; }
    public long TipCents { get; set; }
    public long TotalCents { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime StatusChangedAtUtc { get; set; }
}

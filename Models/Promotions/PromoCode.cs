namespace PizzaWizard.Models.Promotions;

public enum PromoDiscountType
{
    /// <summary>Takes <see cref="PromoCode.DiscountPercent"/> percent off the pre-tax subtotal.</summary>
    PercentOff,

    /// <summary>Takes <see cref="PromoCode.DiscountAmountCents"/> off the pre-tax subtotal.</summary>
    AmountOff,
}

/// <summary>
/// A promo code defined as data. The discount kind, its value, its eligibility condition and
/// which other promos it conflicts with all live on the row, so a new code is a new row.
/// </summary>
public class PromoCode
{
    /// <summary>The code the customer types, stored upper-case, e.g. "ILOVEPIZZA".</summary>
    public required string Code { get; set; }

    public required string Description { get; set; }

    public PromoDiscountType DiscountType { get; set; }

    /// <summary>Used when <see cref="DiscountType"/> is PercentOff, e.g. 10 for 10%.</summary>
    public decimal? DiscountPercent { get; set; }

    /// <summary>Used when <see cref="DiscountType"/> is AmountOff, e.g. 500 for $5.</summary>
    public long? DiscountAmountCents { get; set; }

    /// <summary>
    /// Eligibility: the pre-tax subtotal must be strictly greater than this ("over $20" = 2000).
    /// Null means no minimum.
    /// </summary>
    public long? MinimumSubtotalExclusiveCents { get; set; }

    /// <summary>
    /// Promos that share a group cannot be combined on one order. ILOVEPIZZA and SAVE5 are both
    /// in "order-discount". Null means the promo stacks with anything.
    /// </summary>
    public string? ExclusivityGroup { get; set; }

    public bool IsActive { get; set; } = true;
}

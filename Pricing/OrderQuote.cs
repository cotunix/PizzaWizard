using PizzaWizard.Models.Orders;

namespace PizzaWizard.Pricing;

public sealed record PricedTopping(string Id, string Name);

public sealed record PricedLine(
    int Position,
    string SizeId,
    string SizeName,
    int Quantity,
    IReadOnlyList<PricedTopping> Toppings,
    long UnitPriceCents,
    long LineTotalCents);

public sealed record PricedPromo(string Code, bool Applied, long DiscountCents, string? Message);

/// <summary>The fully priced order, in cents. This is the single source of truth for totals.</summary>
public sealed record OrderQuote(
    IReadOnlyList<PricedLine> Lines,
    IReadOnlyList<PricedPromo> Promos,
    TipType TipType,
    decimal TipValue,
    long SubtotalCents,
    long DiscountCents,
    long TaxCents,
    long TipCents,
    long TotalCents);

public sealed record PricingResult(OrderQuote? Quote, IDictionary<string, string[]>? Errors)
{
    public bool IsValid => Quote is not null;

    public static PricingResult Success(OrderQuote quote) => new(quote, null);

    public static PricingResult Invalid(Dictionary<string, List<string>> errors) =>
        new(null, errors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));
}

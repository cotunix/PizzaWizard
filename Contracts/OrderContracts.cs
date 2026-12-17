using PizzaWizard.Models.Orders;
using PizzaWizard.Pricing;

namespace PizzaWizard.Contracts;

// ---- Requests ----

public record LineItemRequest(string SizeId, int Quantity, List<string>? ToppingIds);

public record TipRequest(TipType Type, decimal Value);

/// <summary>The whole order. Used for quote, create and update (update replaces the order).</summary>
public record OrderRequest(List<LineItemRequest>? LineItems, TipRequest? Tip, List<string>? PromoCodes);

public record UpdateStatusRequest(OrderStatus Status);

// ---- Responses ----
// Every amount is sent twice: in dollars with two decimals for display, and in whole cents
// (the *Cents fields) for any arithmetic a client does. Clients should never add up the dollar
// values, because JavaScript numbers can't represent most decimal fractions exactly.

public record MoneyBreakdown(
    decimal Subtotal,
    decimal Discount,
    decimal Tax,
    decimal Tip,
    decimal Total,
    long SubtotalCents,
    long DiscountCents,
    long TaxCents,
    long TipCents,
    long TotalCents)
{
    public static MoneyBreakdown FromCents(long subtotal, long discount, long tax, long tip, long total) => new(
        Money.ToDollars(subtotal),
        Money.ToDollars(discount),
        Money.ToDollars(tax),
        Money.ToDollars(tip),
        Money.ToDollars(total),
        subtotal,
        discount,
        tax,
        tip,
        total);
}

public record ToppingResponse(string Id, string Name);

public record LineItemResponse(
    string SizeId,
    string SizeName,
    int Quantity,
    IReadOnlyList<ToppingResponse> Toppings,
    decimal UnitPrice,
    decimal LineTotal,
    long UnitPriceCents,
    long LineTotalCents,
    string Description);

public record PromoResponse(string Code, bool Applied, decimal Discount, long DiscountCents, string? Message);

public record QuoteResponse(
    IReadOnlyList<LineItemResponse> LineItems,
    IReadOnlyList<PromoResponse> Promos,
    TipRequest Tip,
    MoneyBreakdown Totals,
    string Description);

public record OrderResponse(
    Guid Id,
    OrderStatus Status,
    int Version,
    IReadOnlyList<LineItemResponse> LineItems,
    IReadOnlyList<PromoResponse> Promos,
    TipRequest Tip,
    MoneyBreakdown Totals,
    string Description,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime StatusChangedAtUtc);

public record SizeResponse(string Id, string Name, decimal BasePrice, long BasePriceCents);

public record ToppingCategoryResponse(
    string Id,
    string Name,
    decimal PricePercentOfBase,
    IReadOnlyList<ToppingResponse> Toppings);

public record MenuResponse(IReadOnlyList<SizeResponse> Sizes, IReadOnlyList<ToppingCategoryResponse> ToppingCategories);

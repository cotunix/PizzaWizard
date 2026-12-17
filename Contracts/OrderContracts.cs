using PizzaWizard.Models.Orders;

namespace PizzaWizard.Contracts;

// ---- Requests ----

public record LineItemRequest(string SizeId, int Quantity, List<string>? ToppingIds);

public record TipRequest(TipType Type, decimal Value);

/// <summary>The whole order. Used for quote, create and update (update replaces the order).</summary>
public record OrderRequest(List<LineItemRequest>? LineItems, TipRequest? Tip, List<string>? PromoCodes);

public record UpdateStatusRequest(OrderStatus Status);

// ---- Responses (all money in dollars with two decimals) ----

public record MoneyBreakdown(decimal Subtotal, decimal Discount, decimal Tax, decimal Tip, decimal Total);

public record ToppingResponse(string Id, string Name);

public record LineItemResponse(
    string SizeId,
    string SizeName,
    int Quantity,
    IReadOnlyList<ToppingResponse> Toppings,
    decimal UnitPrice,
    decimal LineTotal,
    string Description);

public record PromoResponse(string Code, bool Applied, decimal Discount, string? Message);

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

public record SizeResponse(string Id, string Name, decimal BasePrice);

public record ToppingCategoryResponse(
    string Id,
    string Name,
    decimal PricePercentOfBase,
    IReadOnlyList<ToppingResponse> Toppings);

public record MenuResponse(IReadOnlyList<SizeResponse> Sizes, IReadOnlyList<ToppingCategoryResponse> ToppingCategories);

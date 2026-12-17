using PizzaWizard.Models.Orders;
using PizzaWizard.Pricing;

namespace PizzaWizard.Contracts;

public static class OrderMapping
{
    public static string DescribeLine(int quantity, string sizeName, IEnumerable<string> toppingNames)
    {
        var names = toppingNames.ToList();
        var toppings = names.Count == 0 ? "no toppings" : string.Join(", ", names);
        return $"{quantity} x {sizeName} pizza with {toppings}";
    }

    public static QuoteResponse ToResponse(this OrderQuote q)
    {
        var lines = q.Lines.Select(l => new LineItemResponse(
            l.SizeId,
            l.SizeName,
            l.Quantity,
            l.Toppings.Select(t => new ToppingResponse(t.Id, t.Name)).ToList(),
            Money.ToDollars(l.UnitPriceCents),
            Money.ToDollars(l.LineTotalCents),
            l.UnitPriceCents,
            l.LineTotalCents,
            DescribeLine(l.Quantity, l.SizeName, l.Toppings.Select(t => t.Name)))).ToList();

        return new QuoteResponse(
            lines,
            q.Promos.Select(p => new PromoResponse(
                p.Code, p.Applied, Money.ToDollars(p.DiscountCents), p.DiscountCents, p.Message)).ToList(),
            new TipRequest(q.TipType, q.TipValue),
            MoneyBreakdown.FromCents(q.SubtotalCents, q.DiscountCents, q.TaxCents, q.TipCents, q.TotalCents),
            string.Join("\n", lines.Select(l => l.Description)));
    }

    /// <summary>The kitchen's view: the same order without promo codes or tip details.</summary>
    public static KitchenOrderResponse ToKitchenResponse(this Order o)
    {
        var full = o.ToResponse();
        return new KitchenOrderResponse(
            full.Id, full.Status, full.Version, full.LineItems, full.Totals, full.Description,
            full.CreatedAtUtc, full.UpdatedAtUtc, full.StatusChangedAtUtc);
    }

    /// <summary>
    /// For a promo code on a stored order that gave no discount, says why, matching the price
    /// preview's wording. Null when the code was applied.
    /// </summary>
    private static string? NotAppliedMessage(Order order, OrderPromoCode promo)
    {
        if (promo.DiscountCents > 0)
            return null;
        if (promo.PromoCode?.MinimumSubtotalExclusiveCents is long min && order.SubtotalCents <= min)
            return OrderPricer.BelowMinimumMessage(promo.Code, min);
        return $"{promo.Code} didn't reduce this order's total.";
    }

    /// <summary>Built from the stored price snapshot, not re-priced, so it shows what was charged.</summary>
    public static OrderResponse ToResponse(this Order o)
    {
        var lines = o.LineItems.OrderBy(l => l.Position).Select(l =>
        {
            var toppings = l.Toppings
                .Select(t => t.Topping)
                .OrderBy(t => t.Name, StringComparer.Ordinal)
                .Select(t => new ToppingResponse(t.Id, t.Name))
                .ToList();
            return new LineItemResponse(
                l.SizeId,
                l.Size.Name,
                l.Quantity,
                toppings,
                Money.ToDollars(l.UnitPriceCents),
                Money.ToDollars(l.LineTotalCents),
                l.UnitPriceCents,
                l.LineTotalCents,
                DescribeLine(l.Quantity, l.Size.Name, toppings.Select(t => t.Name)));
        }).ToList();

        return new OrderResponse(
            o.Id,
            o.Status,
            o.Version,
            lines,
            o.PromoCodes.OrderBy(p => p.Code, StringComparer.Ordinal)
                .Select(p => new PromoResponse(
                    p.Code, p.DiscountCents > 0, Money.ToDollars(p.DiscountCents), p.DiscountCents, NotAppliedMessage(o, p)))
                .ToList(),
            new TipRequest(o.TipType, o.TipValue),
            MoneyBreakdown.FromCents(o.SubtotalCents, o.DiscountCents, o.TaxCents, o.TipCents, o.TotalCents),
            string.Join("\n", lines.Select(l => l.Description)),
            o.CreatedAtUtc,
            o.UpdatedAtUtc,
            o.StatusChangedAtUtc);
    }
}

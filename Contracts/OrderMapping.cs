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
            DescribeLine(l.Quantity, l.SizeName, l.Toppings.Select(t => t.Name)))).ToList();

        return new QuoteResponse(
            lines,
            q.Promos.Select(p => new PromoResponse(p.Code, p.Applied, Money.ToDollars(p.DiscountCents), p.Message)).ToList(),
            new TipRequest(q.TipType, q.TipValue),
            new MoneyBreakdown(
                Money.ToDollars(q.SubtotalCents),
                Money.ToDollars(q.DiscountCents),
                Money.ToDollars(q.TaxCents),
                Money.ToDollars(q.TipCents),
                Money.ToDollars(q.TotalCents)),
            string.Join("\n", lines.Select(l => l.Description)));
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
                DescribeLine(l.Quantity, l.Size.Name, toppings.Select(t => t.Name)));
        }).ToList();

        return new OrderResponse(
            o.Id,
            o.Status,
            o.Version,
            lines,
            o.PromoCodes.OrderBy(p => p.Code, StringComparer.Ordinal)
                .Select(p => new PromoResponse(p.Code, p.DiscountCents > 0, Money.ToDollars(p.DiscountCents), null))
                .ToList(),
            new TipRequest(o.TipType, o.TipValue),
            new MoneyBreakdown(
                Money.ToDollars(o.SubtotalCents),
                Money.ToDollars(o.DiscountCents),
                Money.ToDollars(o.TaxCents),
                Money.ToDollars(o.TipCents),
                Money.ToDollars(o.TotalCents)),
            string.Join("\n", lines.Select(l => l.Description)),
            o.CreatedAtUtc,
            o.UpdatedAtUtc,
            o.StatusChangedAtUtc);
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PizzaWizard.Contracts;
using PizzaWizard.Data;
using PizzaWizard.Models.Menu;
using PizzaWizard.Models.Orders;
using PizzaWizard.Models.Promotions;

namespace PizzaWizard.Pricing;

/// <summary>
/// Validates and prices an order request. All prices come from menu and promo rows, so a new
/// size, topping, category or promo code is a data change, not a code change here.
/// </summary>
public sealed class OrderPricer(PizzaWizardDbContext db, IOptions<PricingOptions> options)
{
    public async Task<PricingResult> PriceAsync(OrderRequest request, CancellationToken ct = default)
    {
        var sizes = await db.Sizes.AsNoTracking().Where(s => s.IsActive).ToDictionaryAsync(s => s.Id, ct);
        var toppings = await db.Toppings.AsNoTracking().Include(t => t.Category)
            .Where(t => t.IsActive).ToDictionaryAsync(t => t.Id, ct);
        var promos = await db.PromoCodes.AsNoTracking().Where(p => p.IsActive).ToDictionaryAsync(p => p.Code, ct);
        var taxPercent = await db.GetTaxPercentAsync(options.Value.LocationId, ct);

        return Calculate(request, sizes, toppings, promos, taxPercent, options.Value);
    }

    /// <summary>Why a promo code on the order gave no discount. Shared with stored-order responses.</summary>
    public static string BelowMinimumMessage(string code, long minimumSubtotalExclusiveCents) =>
        $"{code} needs an order over {Money.Format(minimumSubtotalExclusiveCents)} before tax, so it wasn't applied.";

    /// <summary>Pure pricing function: no database, so it can be unit tested directly.</summary>
    public static PricingResult Calculate(
        OrderRequest request,
        IReadOnlyDictionary<string, Size> sizes,
        IReadOnlyDictionary<string, Topping> toppings,
        IReadOnlyDictionary<string, PromoCode> promos,
        decimal taxPercent,
        PricingOptions options)
    {
        var errors = new Dictionary<string, List<string>>();
        void Error(string key, string message)
        {
            if (!errors.TryGetValue(key, out var list))
            {
                list = new List<string>();
                errors[key] = list;
            }
            list.Add(message);
        }

        // ---- Line items ----
        var requestLines = request.LineItems ?? new List<LineItemRequest>();
        if (requestLines.Count == 0)
            Error("lineItems", "Add at least one pizza to the order.");
        if (requestLines.Count > options.MaxLineItems)
            Error("lineItems", $"An order can have at most {options.MaxLineItems} line items.");

        var lines = new List<PricedLine>();
        for (var i = 0; i < requestLines.Count; i++)
        {
            var item = requestLines[i];
            var key = $"lineItems[{i}]";
            if (item is null)
            {
                Error(key, "Line item is missing.");
                continue;
            }

            var lineOk = true;
            Size? size = null;
            var sizeId = item.SizeId?.Trim().ToLowerInvariant() ?? "";
            if (!sizes.TryGetValue(sizeId, out size))
            {
                Error($"{key}.sizeId", $"'{item.SizeId}' is not a size on the menu.");
                lineOk = false;
            }

            if (item.Quantity < 1 || item.Quantity > options.MaxQuantityPerLine)
            {
                Error($"{key}.quantity", $"Quantity must be between 1 and {options.MaxQuantityPerLine}.");
                lineOk = false;
            }

            var lineToppings = new List<Topping>();
            var seen = new HashSet<string>();
            foreach (var rawId in item.ToppingIds ?? new List<string>())
            {
                var id = rawId?.Trim().ToLowerInvariant() ?? "";
                if (!toppings.TryGetValue(id, out var topping))
                {
                    Error($"{key}.toppingIds", $"'{rawId}' is not a topping on the menu.");
                    lineOk = false;
                    continue;
                }
                if (!seen.Add(id))
                {
                    Error($"{key}.toppingIds", $"{topping.Name} is listed more than once.");
                    lineOk = false;
                    continue;
                }
                lineToppings.Add(topping);
            }

            if (!lineOk || size is null)
                continue;

            var baseCents = size.BasePriceCents;
            var unitCents = baseCents + lineToppings.Sum(t => Money.PercentOf(baseCents, t.Category.PricePercentOfBase));
            lines.Add(new PricedLine(
                i,
                size.Id,
                size.Name,
                item.Quantity,
                lineToppings.OrderBy(t => t.Name, StringComparer.Ordinal)
                    .Select(t => new PricedTopping(t.Id, t.Name)).ToList(),
                unitCents,
                unitCents * item.Quantity));
        }

        // ---- Promo codes ----
        var enteredPromos = new List<PromoCode>();
        var seenCodes = new HashSet<string>();
        foreach (var raw in request.PromoCodes ?? new List<string>())
        {
            var code = raw?.Trim().ToUpperInvariant() ?? "";
            if (code.Length == 0 || !seenCodes.Add(code))
                continue; // blank or repeated entries are ignored
            if (!promos.TryGetValue(code, out var promo))
            {
                Error("promoCodes", $"'{raw!.Trim()}' is not a valid promo code.");
                continue;
            }
            enteredPromos.Add(promo);
        }

        foreach (var group in enteredPromos
                     .Where(p => p.ExclusivityGroup is not null)
                     .GroupBy(p => p.ExclusivityGroup)
                     .Where(g => g.Count() > 1))
        {
            Error("promoCodes", $"{string.Join(" and ", group.Select(p => p.Code))} can't be used together. Choose one.");
        }

        // ---- Tip ----
        // No tip given means a $0.00 dollar tip.
        var tip = request.Tip ?? new TipRequest(TipType.Amount, 0m);
        switch (tip.Type)
        {
            case TipType.Amount:
                if (tip.Value < 0)
                    Error("tip.value", "Tip can't be negative.");
                else if (decimal.Round(tip.Value, 2) != tip.Value)
                    Error("tip.value", "Tip amount must be in whole cents, e.g. 3.50.");
                else if (tip.Value > options.MaxTipAmount)
                    Error("tip.value", $"Tip can't be more than {Money.Format(Money.RoundToCents(options.MaxTipAmount * 100m))}.");
                break;
            case TipType.Percent:
                if (tip.Value < 0 || tip.Value > options.MaxTipPercent)
                    Error("tip.value", $"Tip percentage must be between 0 and {options.MaxTipPercent}.");
                break;
            default:
                Error("tip.type", "Tip type must be Amount or Percent.");
                break;
        }

        if (errors.Count > 0)
            return PricingResult.Invalid(errors);

        // ---- Totals ----
        var subtotal = lines.Sum(l => l.LineTotalCents);

        long discount = 0;
        var pricedPromos = new List<PricedPromo>();
        foreach (var promo in enteredPromos.OrderBy(p => p.Code, StringComparer.Ordinal))
        {
            if (promo.MinimumSubtotalExclusiveCents is long min && subtotal <= min)
            {
                pricedPromos.Add(new PricedPromo(promo.Code, false, 0, BelowMinimumMessage(promo.Code, min)));
                continue;
            }

            long amount = promo.DiscountType switch
            {
                PromoDiscountType.PercentOff => Money.PercentOf(subtotal, promo.DiscountPercent ?? 0m),
                PromoDiscountType.AmountOff => promo.DiscountAmountCents ?? 0L,
                _ => 0L,
            };
            amount = Math.Min(amount, subtotal - discount); // never discount below $0
            discount += amount;
            pricedPromos.Add(new PricedPromo(promo.Code, true, amount, null));
        }

        var taxable = subtotal - discount;
        var tax = Money.PercentOf(taxable, taxPercent);

        long tipCents = tip.Type switch
        {
            TipType.Amount => Money.RoundToCents(tip.Value * 100m),
            TipType.Percent => Money.PercentOf(taxable + tax, tip.Value),
            _ => 0L,
        };
        return PricingResult.Success(new OrderQuote(
            lines, pricedPromos, tip.Type, tip.Value,
            subtotal, discount, tax, tipCents, taxable + tax + tipCents));
    }
}

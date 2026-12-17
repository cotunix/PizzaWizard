using System.Security.Cryptography;
using System.Text.Json;
using PizzaWizard.Models.Menu;
using PizzaWizard.Models.Promotions;

namespace PizzaWizard.Pricing;

/// <summary>
/// A short fingerprint of every input to pricing. Clients use it (as the menu's ETag) to tell
/// whether the prices they loaded are still current.
/// </summary>
public static class PricingVersion
{
    public static string Compute(
        IEnumerable<Size> sizes,
        IEnumerable<ToppingCategory> categories,
        IEnumerable<PromoCode> promos,
        decimal taxPercent,
        PricingOptions options)
    {
        var canonical = new
        {
            sizes = sizes.OrderBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => new { s.Id, s.Name, s.BasePriceCents }),
            categories = categories.OrderBy(c => c.Id, StringComparer.Ordinal)
                .Select(c => new
                {
                    c.Id,
                    c.Name,
                    c.PricePercentOfBase,
                    toppings = c.Toppings.OrderBy(t => t.Id, StringComparer.Ordinal).Select(t => new { t.Id, t.Name }),
                }),
            promos = promos.OrderBy(p => p.Code, StringComparer.Ordinal)
                .Select(p => new
                {
                    p.Code,
                    p.DiscountType,
                    p.DiscountPercent,
                    p.DiscountAmountCents,
                    p.MinimumSubtotalExclusiveCents,
                    p.ExclusivityGroup,
                }),
            taxPercent,
            options.MaxLineItems,
            options.MaxQuantityPerLine,
            options.MaxTipAmount,
            options.MaxTipPercent,
        };

        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}

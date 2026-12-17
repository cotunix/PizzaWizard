using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PizzaWizard.Contracts;
using PizzaWizard.Data;
using PizzaWizard.Pricing;

namespace PizzaWizard.Endpoints;

public static class MenuEndpoints
{
    public static IEndpointRouteBuilder MapMenuEndpoints(this IEndpointRouteBuilder app)
    {
        // The price list. Clients load it once and price orders themselves; the server checks the
        // total again at submit. Served with an ETag, so a client checking for newer prices gets
        // a tiny 304 when nothing changed.
        app.MapGet("/api/menu", async (
            HttpContext http,
            PizzaWizardDbContext db,
            IOptions<PricingOptions> pricingOptions,
            CancellationToken ct) =>
        {
            var options = pricingOptions.Value;

            var sizes = await db.Sizes.AsNoTracking()
                .Where(s => s.IsActive)
                .OrderBy(s => s.SortOrder)
                .ToListAsync(ct);

            var categories = await db.ToppingCategories.AsNoTracking()
                .Include(c => c.Toppings.Where(t => t.IsActive))
                .OrderBy(c => c.SortOrder)
                .ToListAsync(ct);

            var promos = await db.PromoCodes.AsNoTracking().Where(p => p.IsActive).ToListAsync(ct);
            var taxPercent = await db.GetTaxPercentAsync(options.LocationId, ct);

            var version = PricingVersion.Compute(sizes, categories, promos, taxPercent, options);
            var etag = $"\"{version}\"";
            http.Response.Headers.ETag = etag;
            http.Response.Headers.CacheControl = "no-cache"; // always revalidate, using the ETag

            if (http.Request.Headers.IfNoneMatch.Any(value => value is not null && value.Contains(etag)))
                return Results.StatusCode(StatusCodes.Status304NotModified);

            return Results.Ok(new MenuResponse(
                sizes.Select(s => new SizeResponse(s.Id, s.Name, Money.ToDollars(s.BasePriceCents), s.BasePriceCents)).ToList(),
                categories.Select(c => new ToppingCategoryResponse(
                    c.Id,
                    c.Name,
                    c.PricePercentOfBase,
                    c.Toppings.OrderBy(t => t.Name, StringComparer.Ordinal)
                        .Select(t => new ToppingResponse(t.Id, t.Name)).ToList())).ToList(),
                taxPercent,
                new PricingLimitsResponse(
                    options.MaxLineItems,
                    options.MaxQuantityPerLine,
                    Money.RoundToCents(options.MaxTipAmount * 100m),
                    options.MaxTipPercent),
                version));
        })
        .WithName("GetMenu")
        .WithTags("Menu");

        // One promo code's rule, looked up when the customer applies it.
        app.MapGet("/api/promo-codes/{code}", async (string code, PizzaWizardDbContext db, CancellationToken ct) =>
        {
            var normalized = code.Trim().ToUpperInvariant();
            var promo = await db.PromoCodes.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Code == normalized && p.IsActive, ct);

            if (promo is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Unknown promo code",
                    detail: $"'{code.Trim()}' is not a valid promo code.");
            }

            return Results.Ok(new PromoRuleResponse(
                promo.Code,
                promo.Description,
                promo.DiscountType,
                promo.DiscountPercent,
                promo.DiscountAmountCents,
                promo.MinimumSubtotalExclusiveCents,
                promo.ExclusivityGroup));
        })
        .WithName("GetPromoCode")
        .WithTags("Menu");

        return app;
    }
}

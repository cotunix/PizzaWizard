using Microsoft.EntityFrameworkCore;
using PizzaWizard.Contracts;
using PizzaWizard.Data;
using PizzaWizard.Pricing;

namespace PizzaWizard.Endpoints;

public static class MenuEndpoints
{
    public static IEndpointRouteBuilder MapMenuEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/menu", async (PizzaWizardDbContext db, CancellationToken ct) =>
        {
            var sizes = await db.Sizes.AsNoTracking()
                .Where(s => s.IsActive)
                .OrderBy(s => s.SortOrder)
                .ToListAsync(ct);

            var categories = await db.ToppingCategories.AsNoTracking()
                .Include(c => c.Toppings.Where(t => t.IsActive))
                .OrderBy(c => c.SortOrder)
                .ToListAsync(ct);

            return Results.Ok(new MenuResponse(
                sizes.Select(s => new SizeResponse(s.Id, s.Name, Money.ToDollars(s.BasePriceCents), s.BasePriceCents)).ToList(),
                categories.Select(c => new ToppingCategoryResponse(
                    c.Id,
                    c.Name,
                    c.PricePercentOfBase,
                    c.Toppings.OrderBy(t => t.Name, StringComparer.Ordinal)
                        .Select(t => new ToppingResponse(t.Id, t.Name)).ToList())).ToList()));
        })
        .WithName("GetMenu")
        .WithTags("Menu");

        return app;
    }
}

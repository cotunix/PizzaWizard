using System.Text.Json;
using System.Text.Json.Serialization;
using PizzaWizard.Contracts;
using PizzaWizard.Models.Menu;
using PizzaWizard.Models.Promotions;
using PizzaWizard.Pricing;

namespace PizzaWizard.Tests.Pricing;

/// <summary>
/// The browser prices orders with its own copy of the pricing rules (PizzaWizard.Web/wwwroot/js/pricing.js).
/// Both copies must match these shared cases exactly, so the total a customer sees while building
/// an order is the total the server charges. The cases were priced by a third, independent
/// implementation (TestData/generate-pricing-vectors.mjs). The JS side runs the same file in
/// PizzaWizard.Web/tests/pricing.test.mjs.
/// </summary>
public class SharedPricingVectorTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public void Server_pricer_matches_every_shared_case()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "pricing-vectors.json");
        var file = JsonSerializer.Deserialize<VectorFile>(File.ReadAllText(path), Json)!;

        var sizes = file.Menu.Sizes.ToDictionary(
            s => s.Id,
            s => new Size { Id = s.Id, Name = s.Name, BasePriceCents = s.BasePriceCents });

        var toppings = new Dictionary<string, Topping>();
        foreach (var c in file.Menu.ToppingCategories)
        {
            var category = new ToppingCategory { Id = c.Id, Name = c.Name, PricePercentOfBase = c.PricePercentOfBase };
            foreach (var t in c.Toppings)
                toppings[t.Id] = new Topping { Id = t.Id, Name = t.Name, CategoryId = c.Id, Category = category };
        }

        var promos = file.Promos.ToDictionary(p => p.Code, p => new PromoCode
        {
            Code = p.Code,
            Description = p.Description,
            DiscountType = p.DiscountType,
            DiscountPercent = p.DiscountPercent,
            DiscountAmountCents = p.DiscountAmountCents,
            MinimumSubtotalExclusiveCents = p.MinimumSubtotalExclusiveCents,
            ExclusivityGroup = p.ExclusivityGroup,
        });

        var options = new PricingOptions
        {
            TaxPercent = file.Menu.TaxPercent,
            MaxLineItems = file.Menu.Limits.MaxLineItems,
            MaxQuantityPerLine = file.Menu.Limits.MaxQuantityPerLine,
            MaxTipAmount = file.Menu.Limits.MaxTipAmountCents / 100m,
            MaxTipPercent = file.Menu.Limits.MaxTipPercent,
        };

        Assert.True(file.Cases.Count > 100, "Expected the shared pricing cases to be loaded.");

        foreach (var c in file.Cases)
        {
            var result = OrderPricer.Calculate(c.Request, sizes, toppings, promos, options);
            Assert.True(result.IsValid, c.Name);
            var q = result.Quote!;

            var actualLines = q.Lines.Select(l => new VectorLine(l.UnitPriceCents, l.LineTotalCents)).ToList();
            var actualTotals = (q.SubtotalCents, q.DiscountCents, q.TaxCents, q.TipCents, q.TotalCents);
            var e = c.Expected;
            var expectedTotals = (e.SubtotalCents, e.DiscountCents, e.TaxCents, e.TipCents, e.TotalCents);

            if (!actualLines.SequenceEqual(e.Lines) || actualTotals != expectedTotals)
            {
                Assert.Fail($"{c.Name}: expected lines [{string.Join(", ", e.Lines)}] and totals {expectedTotals}, " +
                            $"got lines [{string.Join(", ", actualLines)}] and totals {actualTotals}.");
            }
        }
    }

    private sealed record VectorFile(VectorMenu Menu, List<VectorPromo> Promos, List<VectorCase> Cases);

    private sealed record VectorMenu(
        List<VectorSize> Sizes,
        List<VectorCategory> ToppingCategories,
        decimal TaxPercent,
        VectorLimits Limits);

    private sealed record VectorSize(string Id, string Name, long BasePriceCents);

    private sealed record VectorCategory(string Id, string Name, decimal PricePercentOfBase, List<VectorTopping> Toppings);

    private sealed record VectorTopping(string Id, string Name);

    private sealed record VectorLimits(int MaxLineItems, int MaxQuantityPerLine, long MaxTipAmountCents, decimal MaxTipPercent);

    private sealed record VectorPromo(
        string Code,
        string Description,
        PromoDiscountType DiscountType,
        decimal? DiscountPercent,
        long? DiscountAmountCents,
        long? MinimumSubtotalExclusiveCents,
        string? ExclusivityGroup);

    private sealed record VectorCase(string Name, OrderRequest Request, VectorExpected Expected);

    private sealed record VectorExpected(
        List<VectorLine> Lines,
        long SubtotalCents,
        long DiscountCents,
        long TaxCents,
        long TipCents,
        long TotalCents);

    private sealed record VectorLine(long UnitPriceCents, long LineTotalCents);
}

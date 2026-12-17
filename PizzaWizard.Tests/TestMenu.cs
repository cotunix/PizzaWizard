using PizzaWizard.Contracts;
using PizzaWizard.Models.Menu;
using PizzaWizard.Models.Orders;
using PizzaWizard.Models.Promotions;
using PizzaWizard.Pricing;

namespace PizzaWizard.Tests;

/// <summary>
/// The menu from the take-home spec, built in memory so pricing can be tested without a database.
/// Tests can add rows to these dictionaries to simulate menu changes.
/// </summary>
public sealed class TestMenu
{
    public ToppingCategory Basic { get; } = new() { Id = "basic", Name = "Basic", PricePercentOfBase = 8m };
    public ToppingCategory Premium { get; } = new() { Id = "premium", Name = "Premium", PricePercentOfBase = 11m };

    public Dictionary<string, Size> Sizes { get; } = new()
    {
        ["small"] = new Size { Id = "small", Name = "Small", BasePriceCents = 500 },
        ["medium"] = new Size { Id = "medium", Name = "Medium", BasePriceCents = 700 },
        ["large"] = new Size { Id = "large", Name = "Large", BasePriceCents = 1200 },
    };

    public Dictionary<string, Topping> Toppings { get; } = new();

    public Dictionary<string, PromoCode> Promos { get; } = new()
    {
        ["ILOVEPIZZA"] = new PromoCode
        {
            Code = "ILOVEPIZZA",
            Description = "10% off",
            DiscountType = PromoDiscountType.PercentOff,
            DiscountPercent = 10m,
            ExclusivityGroup = "order-discount",
        },
        ["SAVE5"] = new PromoCode
        {
            Code = "SAVE5",
            Description = "$5 off over $20",
            DiscountType = PromoDiscountType.AmountOff,
            DiscountAmountCents = 500,
            MinimumSubtotalExclusiveCents = 2000,
            ExclusivityGroup = "order-discount",
        },
    };

    /// <summary>The spec's 6.5%. In the app this comes from the LocationTaxRates table.</summary>
    public decimal TaxPercent { get; set; } = 6.5m;

    public PricingOptions Options { get; } = new();

    public TestMenu()
    {
        foreach (var (id, name) in new[]
                 {
                     ("pepperoni", "Pepperoni"), ("sausage", "Sausage"), ("extra-cheese", "Extra cheese"),
                     ("onions", "Onions"), ("black-olives", "Black olives"), ("green-peppers", "Green peppers"),
                 })
            AddTopping(id, name, Basic);

        foreach (var (id, name) in new[]
                 {
                     ("bacon", "Bacon"), ("chicken", "Chicken"), ("garlic", "Garlic"),
                     ("artichoke-hearts", "Artichoke hearts"), ("sun-dried-tomatoes", "Sun-dried tomatoes"),
                     ("pineapple", "Pineapple"),
                 })
            AddTopping(id, name, Premium);
    }

    public void AddTopping(string id, string name, ToppingCategory category) =>
        Toppings[id] = new Topping { Id = id, Name = name, CategoryId = category.Id, Category = category };

    public PricingResult Price(OrderRequest request) =>
        OrderPricer.Calculate(request, Sizes, Toppings, Promos, TaxPercent, Options);

    /// <summary>Prices a request that is expected to be valid and returns the quote.</summary>
    public OrderQuote Quote(OrderRequest request)
    {
        var result = Price(request);
        if (!result.IsValid)
        {
            // Build the message only on failure: Errors is null when the order is valid.
            Assert.Fail("Expected a valid order but got: " +
                string.Join("; ", result.Errors!.SelectMany(e => e.Value.Select(m => $"{e.Key}: {m}"))));
        }
        return result.Quote!;
    }

    // ---- Request builders ----

    public static LineItemRequest Line(string sizeId, int quantity = 1, params string[] toppingIds) =>
        new(sizeId, quantity, toppingIds.ToList());

    public static OrderRequest Order(params LineItemRequest[] lines) => new(lines.ToList(), null, null);

    public static OrderRequest WithPromos(OrderRequest request, params string[] codes) =>
        request with { PromoCodes = codes.ToList() };

    public static OrderRequest WithTip(OrderRequest request, TipType type, decimal value) =>
        request with { Tip = new TipRequest(type, value) };
}

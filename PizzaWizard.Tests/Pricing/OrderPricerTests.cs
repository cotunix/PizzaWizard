using PizzaWizard.Contracts;
using TipType = PizzaWizard.Models.Orders.TipType;
using PizzaWizard.Models.Promotions;
using PizzaWizard.Models.Menu;
using PizzaWizard.Pricing;
using static PizzaWizard.Tests.TestMenu;

namespace PizzaWizard.Tests.Pricing;

public class OrderPricerTests
{
    private readonly TestMenu _menu = new();

    // ---- Menu prices ----

    [Theory]
    [InlineData("small", 500)]
    [InlineData("medium", 700)]
    [InlineData("large", 1200)]
    public void Plain_pizza_costs_its_base_price(string size, long expectedCents)
    {
        var quote = _menu.Quote(Order(Line(size)));
        Assert.Equal(expectedCents, quote.SubtotalCents);
    }

    [Theory]
    [InlineData("small", "pepperoni", 540)]   // 500 + 8%
    [InlineData("medium", "pepperoni", 756)]  // 700 + 8%
    [InlineData("large", "pepperoni", 1296)]  // 1200 + 8%
    [InlineData("small", "bacon", 555)]       // 500 + 11%
    [InlineData("medium", "bacon", 777)]      // 700 + 11%
    [InlineData("large", "bacon", 1332)]      // 1200 + 11%
    public void Topping_costs_its_category_percent_of_the_base_price(string size, string topping, long expectedCents)
    {
        var quote = _menu.Quote(Order(Line(size, 1, topping)));
        Assert.Equal(expectedCents, quote.Lines[0].UnitPriceCents);
    }

    [Fact]
    public void Toppings_add_up_and_quantity_multiplies_the_unit_price()
    {
        // 1200 + 96 + 96 + 132 = 1524 each, x3
        var quote = _menu.Quote(Order(Line("large", 3, "pepperoni", "sausage", "bacon")));

        Assert.Equal(1524, quote.Lines[0].UnitPriceCents);
        Assert.Equal(4572, quote.Lines[0].LineTotalCents);
        Assert.Equal(4572, quote.SubtotalCents);
    }

    [Fact]
    public void Ids_are_matched_case_insensitively_and_trimmed()
    {
        var quote = _menu.Quote(Order(Line(" LARGE ", 1, "Pepperoni")));
        Assert.Equal(1296, quote.SubtotalCents);
    }

    // ---- Worked examples, checked by hand ----

    [Fact]
    public void Worked_example_with_SAVE5_and_percent_tip()
    {
        // 2 x Large (pepperoni, bacon) = 2 x 1428 = 2856; 1 x Small plain = 500; subtotal 3356
        // SAVE5: -500 -> 2856; tax 6.5% = 185.64 -> 186; bill 3042; tip 15% = 456.3 -> 456
        var request = WithTip(
            WithPromos(Order(Line("large", 2, "pepperoni", "bacon"), Line("small")), "SAVE5"),
            TipType.Percent, 15m);

        var q = _menu.Quote(request);

        Assert.Equal(3356, q.SubtotalCents);
        Assert.Equal(500, q.DiscountCents);
        Assert.Equal(186, q.TaxCents);
        Assert.Equal(456, q.TipCents);
        Assert.Equal(3498, q.TotalCents);
    }

    [Fact]
    public void ILOVEPIZZA_takes_10_percent_off_before_tax()
    {
        // subtotal 3356; 10% = 335.6 -> 336; taxable 3020; tax 196.3 -> 196; total 3216
        var q = _menu.Quote(WithPromos(Order(Line("large", 2, "pepperoni", "bacon"), Line("small")), "ILOVEPIZZA"));

        Assert.Equal(336, q.DiscountCents);
        Assert.Equal(196, q.TaxCents);
        Assert.Equal(3216, q.TotalCents);
    }

    // ---- SAVE5 condition ----

    [Fact]
    public void SAVE5_is_not_applied_at_exactly_20_dollars()
    {
        var q = _menu.Quote(WithPromos(Order(Line("small", 4)), "SAVE5")); // exactly 2000

        Assert.Equal(2000, q.SubtotalCents);
        Assert.Equal(0, q.DiscountCents);
        var promo = Assert.Single(q.Promos);
        Assert.False(promo.Applied);
        Assert.Contains("over $20.00", promo.Message);
    }

    [Fact]
    public void SAVE5_applies_just_over_20_dollars()
    {
        var q = _menu.Quote(WithPromos(Order(Line("small", 3), Line("small", 1, "pepperoni")), "SAVE5")); // 2040

        Assert.Equal(2040, q.SubtotalCents);
        Assert.Equal(500, q.DiscountCents);
        Assert.True(Assert.Single(q.Promos).Applied);
    }

    // ---- Promo validation ----

    [Fact]
    public void SAVE5_and_ILOVEPIZZA_cannot_be_combined()
    {
        var result = _menu.Price(WithPromos(Order(Line("large", 3)), "SAVE5", "ILOVEPIZZA"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors!["promoCodes"], m => m.Contains("can't be used together"));
    }

    [Fact]
    public void Unknown_promo_code_is_rejected_with_a_message()
    {
        var result = _menu.Price(WithPromos(Order(Line("large")), "FREEPIZZA"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors!["promoCodes"], m => m.Contains("'FREEPIZZA' is not a valid promo code"));
    }

    [Fact]
    public void Promo_codes_are_case_insensitive_and_duplicates_count_once()
    {
        var q = _menu.Quote(WithPromos(Order(Line("large", 2)), " save5 ", "SAVE5"));

        Assert.Equal(500, q.DiscountCents);
        Assert.Single(q.Promos);
    }

    [Fact]
    public void Discount_never_takes_the_order_below_zero()
    {
        _menu.Promos["BIGDEAL"] = new PromoCode
        {
            Code = "BIGDEAL",
            Description = "$100 off",
            DiscountType = PromoDiscountType.AmountOff,
            DiscountAmountCents = 10_000,
        };

        var q = _menu.Quote(WithPromos(Order(Line("small")), "BIGDEAL"));

        Assert.Equal(500, q.DiscountCents);
        Assert.Equal(0, q.TaxCents);
        Assert.Equal(0, q.TotalCents);
    }

    // ---- Tips ----

    [Fact]
    public void Dollar_tip_is_added_as_entered()
    {
        var q = _menu.Quote(WithTip(Order(Line("large")), TipType.Amount, 3.50m));

        Assert.Equal(350, q.TipCents);
        Assert.Equal(1200 + 78 + 350, q.TotalCents);
    }

    [Fact]
    public void Percent_tip_is_a_percentage_of_the_bill_after_discount_and_tax()
    {
        // 1200 + 78 tax = 1278; 20% = 255.6 -> 256
        var q = _menu.Quote(WithTip(Order(Line("large")), TipType.Percent, 20m));

        Assert.Equal(256, q.TipCents);
        Assert.Equal(1534, q.TotalCents);
    }

    [Fact]
    public void Missing_tip_defaults_to_a_zero_dollar_tip()
    {
        var q = _menu.Quote(Order(Line("large"))); // no tip in the request

        Assert.Equal(TipType.Amount, q.TipType);
        Assert.Equal(0m, q.TipValue);
        Assert.Equal(0, q.TipCents);
        Assert.Equal(1278, q.TotalCents);
    }

    [Theory]
    [InlineData(TipType.Amount)]
    [InlineData(TipType.Percent)]
    public void Zero_tip_in_either_mode_adds_nothing(TipType type)
    {
        var q = _menu.Quote(WithTip(Order(Line("large")), type, 0m));

        Assert.Equal(0, q.TipCents);
        Assert.Equal(1278, q.TotalCents);
    }

    [Fact]
    public void Unknown_tip_type_is_rejected()
    {
        var result = _menu.Price(WithTip(Order(Line("large")), (TipType)99, 1m));
        Assert.True(result.Errors!.ContainsKey("tip.type"));
    }

    [Theory]
    [InlineData(TipType.Amount, -1)]
    [InlineData(TipType.Amount, 1.234)]   // fractions of a cent
    [InlineData(TipType.Amount, 5000)]    // over the configured max
    [InlineData(TipType.Percent, -5)]
    [InlineData(TipType.Percent, 150)]
    public void Invalid_tips_are_rejected(TipType type, double value)
    {
        var result = _menu.Price(WithTip(Order(Line("large")), type, (decimal)value));

        Assert.False(result.IsValid);
        Assert.True(result.Errors!.ContainsKey("tip.value"));
    }

    // ---- Line item validation ----

    [Fact]
    public void Order_must_have_at_least_one_line_item()
    {
        Assert.True(_menu.Price(Order()).Errors!.ContainsKey("lineItems"));
        Assert.True(_menu.Price(new OrderRequest(null, null, null)).Errors!.ContainsKey("lineItems"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public void Quantity_must_be_within_limits(int quantity)
    {
        var result = _menu.Price(Order(Line("large", quantity)));
        Assert.True(result.Errors!.ContainsKey("lineItems[0].quantity"));
    }

    [Fact]
    public void Unknown_size_is_rejected()
    {
        var result = _menu.Price(Order(Line("gigantic")));
        Assert.True(result.Errors!.ContainsKey("lineItems[0].sizeId"));
    }

    [Fact]
    public void Unknown_and_duplicate_toppings_are_rejected()
    {
        var unknown = _menu.Price(Order(Line("large", 1, "anchovies")));
        var duplicate = _menu.Price(Order(Line("large", 1, "pepperoni", "PEPPERONI")));

        Assert.Contains(unknown.Errors!["lineItems[0].toppingIds"], m => m.Contains("anchovies"));
        Assert.Contains(duplicate.Errors!["lineItems[0].toppingIds"], m => m.Contains("more than once"));
    }

    [Fact]
    public void All_problems_are_reported_together()
    {
        var request = WithTip(
            WithPromos(Order(Line("large", 1), Line("huge", 0, "anchovies")), "NOPE"),
            TipType.Amount, -2m);

        var errors = _menu.Price(request).Errors!;

        Assert.Contains("lineItems[1].sizeId", errors.Keys);
        Assert.Contains("lineItems[1].quantity", errors.Keys);
        Assert.Contains("lineItems[1].toppingIds", errors.Keys);
        Assert.Contains("promoCodes", errors.Keys);
        Assert.Contains("tip.value", errors.Keys);
    }

    // ---- Extensibility: new menu rows and promos price with no code changes ----

    [Fact]
    public void New_size_category_and_topping_are_priced_from_data()
    {
        _menu.Sizes["xl"] = new Size { Id = "xl", Name = "Extra large", BasePriceCents = 1500 };
        var gourmet = new ToppingCategory { Id = "gourmet", Name = "Gourmet", PricePercentOfBase = 15m };
        _menu.AddTopping("truffle", "Truffle", gourmet);

        var q = _menu.Quote(Order(Line("xl", 2, "truffle", "pepperoni")));

        // 1500 + 15% (225) + 8% (120) = 1845 each
        Assert.Equal(1845, q.Lines[0].UnitPriceCents);
        Assert.Equal(3690, q.SubtotalCents);
    }

    [Fact]
    public void New_promo_without_a_group_stacks_and_one_in_the_group_conflicts()
    {
        _menu.Promos["TAKE2"] = new PromoCode
        {
            Code = "TAKE2",
            Description = "$2 off",
            DiscountType = PromoDiscountType.AmountOff,
            DiscountAmountCents = 200,
        };
        _menu.Promos["HALFOFF"] = new PromoCode
        {
            Code = "HALFOFF",
            Description = "50% off",
            DiscountType = PromoDiscountType.PercentOff,
            DiscountPercent = 50m,
            ExclusivityGroup = "order-discount",
        };

        var stacked = _menu.Quote(WithPromos(Order(Line("large")), "ILOVEPIZZA", "TAKE2"));
        var conflicting = _menu.Price(WithPromos(Order(Line("large", 3)), "HALFOFF", "SAVE5"));

        Assert.Equal(120 + 200, stacked.DiscountCents);
        Assert.False(conflicting.IsValid);
    }

    // ---- Invariants over many generated orders ----

    [Fact]
    public void Totals_are_internally_consistent_for_many_random_orders()
    {
        var random = new Random(20261217);
        var sizeIds = _menu.Sizes.Keys.ToArray();
        var toppingIds = _menu.Toppings.Keys.ToArray();
        string[][] promoChoices = [[], ["ILOVEPIZZA"], ["SAVE5"]];

        for (var n = 0; n < 1000; n++)
        {
            var lines = Enumerable.Range(0, random.Next(1, 6))
                .Select(_ => Line(
                    sizeIds[random.Next(sizeIds.Length)],
                    random.Next(1, 6),
                    toppingIds.OrderBy(_ => random.Next()).Take(random.Next(0, 5)).ToArray()))
                .ToArray();

            var request = WithPromos(Order(lines), promoChoices[random.Next(promoChoices.Length)]);
            request = random.Next(3) switch
            {
                0 => request,
                1 => WithTip(request, TipType.Amount, random.Next(0, 2000) / 100m),
                _ => WithTip(request, TipType.Percent, random.Next(0, 31)),
            };

            var q = _menu.Quote(request);

            foreach (var line in q.Lines)
                Assert.Equal(line.UnitPriceCents * line.Quantity, line.LineTotalCents);
            Assert.Equal(q.Lines.Sum(l => l.LineTotalCents), q.SubtotalCents);
            Assert.InRange(q.DiscountCents, 0, q.SubtotalCents);
            Assert.Equal(q.Promos.Sum(p => p.DiscountCents), q.DiscountCents);
            Assert.Equal(Money.PercentOf(q.SubtotalCents - q.DiscountCents, 6.5m), q.TaxCents);
            Assert.True(q.TipCents >= 0);
            Assert.Equal(q.SubtotalCents - q.DiscountCents + q.TaxCents + q.TipCents, q.TotalCents);

            // Same input, same price.
            Assert.Equal(q.TotalCents, _menu.Quote(request).TotalCents);
        }
    }
}

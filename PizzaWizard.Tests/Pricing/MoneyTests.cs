using System.Globalization;
using PizzaWizard.Pricing;

namespace PizzaWizard.Tests.Pricing;

public class MoneyTests
{
    [Theory]
    [InlineData(1000, 6.5, 65)]   // exact
    [InlineData(100, 6.5, 7)]     // 6.5 cents rounds half away from zero
    [InlineData(300, 6.5, 20)]    // 19.5 cents -> 20
    [InlineData(1234, 6.5, 80)]   // 80.21 -> 80
    [InlineData(3356, 10, 336)]   // 335.6 -> 336
    [InlineData(0, 6.5, 0)]
    public void PercentOf_rounds_to_whole_cents_half_away_from_zero(long cents, double percent, long expected) =>
        Assert.Equal(expected, Money.PercentOf(cents, (decimal)percent));

    [Theory]
    [InlineData(500, "5.00")]
    [InlineData(1234, "12.34")]
    [InlineData(5, "0.05")]
    [InlineData(0, "0.00")]
    public void ToDollars_always_has_two_decimal_places(long cents, string expected) =>
        Assert.Equal(expected, Money.ToDollars(cents).ToString(CultureInfo.InvariantCulture));

    [Fact]
    public void Format_shows_dollars_and_cents() => Assert.Equal("$20.00", Money.Format(2000));
}

using System.Globalization;

namespace PizzaWizard.Pricing;

/// <summary>
/// All money is held as whole cents (long). The only place fractions of a cent can appear is a
/// percentage, and every percentage goes through <see cref="PercentOf"/>, which rounds half away
/// from zero straight back to whole cents.
/// </summary>
public static class Money
{
    private static readonly CultureInfo UsCulture = CultureInfo.GetCultureInfo("en-US");

    public static long RoundToCents(decimal cents) =>
        (long)Math.Round(cents, 0, MidpointRounding.AwayFromZero);

    public static long PercentOf(long cents, decimal percent) => RoundToCents(cents * percent / 100m);

    /// <summary>Cents to dollars with exactly two decimal places (500 -> 5.00).</summary>
    public static decimal ToDollars(long cents) => cents / 100m + 0.00m;

    public static string Format(long cents) => ToDollars(cents).ToString("C", UsCulture);
}

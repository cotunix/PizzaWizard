namespace PizzaWizard.Pricing;

/// <summary>Bound from the "Pricing" section of appsettings.json.</summary>
public class PricingOptions
{
    public const string SectionName = "Pricing";

    /// <summary>
    /// Which row of the LocationTaxRates table this service charges tax from. Prices and tax rates
    /// themselves live only in the database; this just says which restaurant this deployment is.
    /// </summary>
    public string LocationId { get; set; } = "main";

    // Validation limits (not prices):
    public int MaxLineItems { get; set; } = 50;
    public int MaxQuantityPerLine { get; set; } = 100;
    public decimal MaxTipAmount { get; set; } = 1000m;
    public decimal MaxTipPercent { get; set; } = 100m;
}

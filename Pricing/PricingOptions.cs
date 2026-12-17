namespace PizzaWizard.Pricing;

/// <summary>Bound from the "Pricing" section of appsettings.json.</summary>
public class PricingOptions
{
    public const string SectionName = "Pricing";

    public decimal TaxPercent { get; set; } = 6.5m;
    public int MaxLineItems { get; set; } = 50;
    public int MaxQuantityPerLine { get; set; } = 100;
    public decimal MaxTipAmount { get; set; } = 1000m;
    public decimal MaxTipPercent { get; set; } = 100m;
}

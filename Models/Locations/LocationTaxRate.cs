namespace PizzaWizard.Models.Locations;

/// <summary>
/// The sales tax rate charged at a restaurant location. One row per location.
/// This table exists to hold tax rates, the one price input that depends on where the restaurant
/// is. It is not a general "locations" table: addresses, hours and the like don't belong here.
/// The brief has a single restaurant, so there is one row ("main"); the service prices orders for
/// the location named by the Pricing:LocationId setting.
/// </summary>
public class LocationTaxRate
{
    /// <summary>Stable slug for the location, e.g. "main".</summary>
    public required string LocationId { get; set; }

    /// <summary>Display name, only so a person reading the table knows which restaurant a row is.</summary>
    public required string LocationName { get; set; }

    /// <summary>Sales tax as a percentage of the discounted subtotal, e.g. 6.5 for 6.5%.</summary>
    public decimal TaxPercent { get; set; }
}

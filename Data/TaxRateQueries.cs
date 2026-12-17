using Microsoft.EntityFrameworkCore;

namespace PizzaWizard.Data;

public static class TaxRateQueries
{
    /// <summary>The tax rate for a location, from the LocationTaxRates table.</summary>
    /// <exception cref="InvalidOperationException">The location has no tax rate row.</exception>
    public static async Task<decimal> GetTaxPercentAsync(
        this PizzaWizardDbContext db, string locationId, CancellationToken ct = default)
    {
        var taxPercent = await db.LocationTaxRates.AsNoTracking()
            .Where(t => t.LocationId == locationId)
            .Select(t => (decimal?)t.TaxPercent)
            .FirstOrDefaultAsync(ct);

        return taxPercent ?? throw new InvalidOperationException(
            $"No tax rate is set up for location '{locationId}'. Add a row to the LocationTaxRates table " +
            "or change the Pricing:LocationId setting.");
    }
}

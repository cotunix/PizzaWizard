namespace PizzaWizard.Models.Menu;

/// <summary>
/// A pricing tier for toppings (Basic, Premium, ...). Each topping in the category costs
/// <see cref="PricePercentOfBase"/> percent of the pizza's base price.
/// </summary>
public class ToppingCategory
{
    public required string Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Percent of the base pizza price, e.g. 8 for Basic, 11 for Premium.</summary>
    public decimal PricePercentOfBase { get; set; }

    public int SortOrder { get; set; }

    public List<Topping> Toppings { get; set; } = [];
}

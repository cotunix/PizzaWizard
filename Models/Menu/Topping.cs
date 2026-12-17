namespace PizzaWizard.Models.Menu;

public class Topping
{
    public required string Id { get; set; }

    public required string Name { get; set; }

    public required string CategoryId { get; set; }
    public ToppingCategory Category { get; set; } = null!;

    public bool IsActive { get; set; } = true;
}

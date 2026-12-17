using PizzaWizard.Models.Menu;

namespace PizzaWizard.Models.Orders;

/// <summary>
/// Join between a line item and a topping. The composite key (LineItemId, ToppingId) means a
/// topping appears at most once per pizza (no "double pepperoni").
/// </summary>
public class OrderLineItemTopping
{
    public int LineItemId { get; set; }
    public OrderLineItem LineItem { get; set; } = null!;

    public required string ToppingId { get; set; }
    public Topping Topping { get; set; } = null!;
}

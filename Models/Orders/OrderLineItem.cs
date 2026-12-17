using PizzaWizard.Models.Menu;

namespace PizzaWizard.Models.Orders;

/// <summary>One line of an order: a size, a quantity, and zero or more toppings.</summary>
public class OrderLineItem
{
    public int Id { get; set; }

    public Guid OrderId { get; set; }
    public Order Order { get; set; } = null!;

    public required string SizeId { get; set; }
    public Size Size { get; set; } = null!;

    /// <summary>Must be at least 1.</summary>
    public int Quantity { get; set; } = 1;

    /// <summary>Keeps line items in the order the customer added them, for the order description.</summary>
    public int Position { get; set; }

    /// <summary>Price of one pizza (base + toppings) in cents, captured when the order was priced.</summary>
    public long UnitPriceCents { get; set; }

    /// <summary>UnitPriceCents x Quantity.</summary>
    public long LineTotalCents { get; set; }

    public List<OrderLineItemTopping> Toppings { get; set; } = [];
}

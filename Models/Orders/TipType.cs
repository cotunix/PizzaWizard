namespace PizzaWizard.Models.Orders;

public enum TipType
{
    None,

    /// <summary><see cref="Order.TipValue"/> is a dollar amount, e.g. 3.50.</summary>
    Amount,

    /// <summary><see cref="Order.TipValue"/> is a percentage of the bill, e.g. 15 for 15%.</summary>
    Percent,
}

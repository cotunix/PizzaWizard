namespace PizzaWizard.Models.Orders;

/// <summary>How the customer entered the tip. There is no "no tip" option: no tip is a $0.00 tip.</summary>
public enum TipType
{
    /// <summary><see cref="Order.TipValue"/> is a dollar amount, e.g. 3.50. This is the default.</summary>
    Amount,

    /// <summary><see cref="Order.TipValue"/> is a percentage of the bill, e.g. 15 for 15%.</summary>
    Percent,
}

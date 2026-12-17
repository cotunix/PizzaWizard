using PizzaWizard.Models.Promotions;

namespace PizzaWizard.Models.Orders;

/// <summary>
/// A promo code applied to an order. A collection rather than a single field so that
/// combinable promos can stack and conflicts are checked via <see cref="PromoCode.ExclusivityGroup"/>.
/// </summary>
public class OrderPromoCode
{
    public Guid OrderId { get; set; }
    public Order Order { get; set; } = null!;

    public required string Code { get; set; }
    public PromoCode PromoCode { get; set; } = null!;
}

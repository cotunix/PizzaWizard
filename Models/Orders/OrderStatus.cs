namespace PizzaWizard.Models.Orders;

public enum OrderStatus
{
    NotStarted,
    Started,
    ReadyForPickup,
    Delivered,

    /// <summary>Not one of the four statuses in the spec, but a cancelled order needs a terminal state.</summary>
    Cancelled,
}

/// <summary>The only allowed status transitions. Everything else is rejected.</summary>
public static class OrderStatusTransitions
{
    private static readonly Dictionary<OrderStatus, OrderStatus[]> Allowed = new()
    {
        [OrderStatus.NotStarted] = [OrderStatus.Started, OrderStatus.Cancelled],
        [OrderStatus.Started] = [OrderStatus.ReadyForPickup],
        [OrderStatus.ReadyForPickup] = [OrderStatus.Delivered],
        [OrderStatus.Delivered] = [],
        [OrderStatus.Cancelled] = [],
    };

    public static bool CanTransition(OrderStatus from, OrderStatus to) =>
        Allowed.TryGetValue(from, out var targets) && targets.Contains(to);

    /// <summary>Customers may update or cancel only before the kitchen starts.</summary>
    public static bool IsCustomerModifiable(OrderStatus status) => status == OrderStatus.NotStarted;
}

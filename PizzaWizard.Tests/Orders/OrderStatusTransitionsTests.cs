using PizzaWizard.Models.Orders;

namespace PizzaWizard.Tests.Orders;

public class OrderStatusTransitionsTests
{
    public static TheoryData<OrderStatus, OrderStatus> AllowedTransitions => new()
    {
        { OrderStatus.NotStarted, OrderStatus.Started },
        { OrderStatus.NotStarted, OrderStatus.Cancelled },
        { OrderStatus.Started, OrderStatus.ReadyForPickup },
        { OrderStatus.ReadyForPickup, OrderStatus.Delivered },
    };

    [Theory]
    [MemberData(nameof(AllowedTransitions))]
    public void Allowed_transitions_are_permitted(OrderStatus from, OrderStatus to) =>
        Assert.True(OrderStatusTransitions.CanTransition(from, to));

    [Fact]
    public void Every_other_transition_is_rejected()
    {
        var allowed = AllowedTransitions.Select(row => ((OrderStatus)row[0], (OrderStatus)row[1])).ToHashSet();

        foreach (var from in Enum.GetValues<OrderStatus>())
        foreach (var to in Enum.GetValues<OrderStatus>())
        {
            if (!allowed.Contains((from, to)))
                Assert.False(OrderStatusTransitions.CanTransition(from, to), $"{from} -> {to} should not be allowed");
        }
    }

    [Fact]
    public void Customers_can_only_change_orders_that_are_not_started()
    {
        foreach (var status in Enum.GetValues<OrderStatus>())
            Assert.Equal(status == OrderStatus.NotStarted, OrderStatusTransitions.IsCustomerModifiable(status));
    }
}

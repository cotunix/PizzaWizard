using Microsoft.EntityFrameworkCore;
using PizzaWizard.Contracts;
using PizzaWizard.Data;
using PizzaWizard.Models.Orders;

namespace PizzaWizard.Endpoints;

/// <summary>
/// The restaurant side. This is how order status is advanced in this exercise: call
/// PUT /api/kitchen/orders/{id}/status with the next status. No auth, per the brief.
/// </summary>
public static class KitchenEndpoints
{
    public static IEndpointRouteBuilder MapKitchenEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/kitchen/orders").WithTags("Kitchen");

        group.MapGet("/", async (OrderStatus? status, PizzaWizardDbContext db, CancellationToken ct) =>
        {
            var query = db.Orders.AsNoTracking().WithDetails();
            if (status is OrderStatus wanted)
                query = query.Where(o => o.Status == wanted);

            var orders = await query.OrderBy(o => o.CreatedAtUtc).ToListAsync(ct);
            return Results.Ok(orders.Select(o => o.ToKitchenResponse()).ToList());
        })
        .WithName("ListKitchenOrders");

        group.MapPut("/{id:guid}/status", (Guid id, UpdateStatusRequest request, PizzaWizardDbContext db, CancellationToken ct) =>
        {
            if (!Enum.IsDefined(request.Status))
            {
                return Task.FromResult(Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["status"] = ["Status must be NotStarted, Started, ReadyForPickup, Delivered or Cancelled."],
                }));
            }
            return OrderEndpoints.ChangeStatusAsync(db, id, request.Status, ct, forKitchen: true);
        })
        .WithName("SetOrderStatus");

        return app;
    }
}

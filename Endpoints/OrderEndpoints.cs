using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PizzaWizard.Contracts;
using PizzaWizard.Data;
using PizzaWizard.Models.Orders;
using PizzaWizard.Pricing;

namespace PizzaWizard.Endpoints;

public static class OrderEndpoints
{
    public const string IdempotencyHeader = "Idempotency-Key";

    /// <summary>Problem type returned when the customer's expected total no longer matches.</summary>
    public const string PriceChangedType = "/problems/price-changed";

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orders").WithTags("Orders");

        // Price a draft order without saving it. The builder calls this on every change so the
        // running total comes from the same code that prices the real order.
        group.MapPost("/quote", async (OrderRequest request, OrderPricer pricer, CancellationToken ct) =>
        {
            var pricing = await pricer.PriceAsync(request, ct);
            return pricing.IsValid
                ? Results.Ok(pricing.Quote!.ToResponse())
                : Results.ValidationProblem(pricing.Errors!);
        })
        .WithName("QuoteOrder");

        // Submit an order. Requires an Idempotency-Key header so a retry after a timeout returns
        // the order that was already created instead of making a second one.
        group.MapPost("/", async (
            OrderRequest request,
            [FromHeader(Name = IdempotencyHeader)] string? idempotencyKey,
            PizzaWizardDbContext db,
            OrderPricer pricer,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Missing Idempotency-Key",
                    detail: $"Send an {IdempotencyHeader} header (up to 100 characters, e.g. a GUID) so retries don't create duplicate orders.");
            }

            var requestHash = HashRequest(request);
            var replay = await FindReplayAsync(db, idempotencyKey, requestHash, ct);
            if (replay is not null)
                return replay;

            var pricing = await pricer.PriceAsync(request, ct);
            if (!pricing.IsValid)
                return Results.ValidationProblem(pricing.Errors!);
            if (PriceChanged(request, pricing.Quote!) is { } priceChanged)
                return priceChanged; // nothing saved; the key stays unused

            var now = DateTime.UtcNow;
            var order = new Order
            {
                Id = Guid.NewGuid(),
                Status = OrderStatus.NotStarted,
                IdempotencyKey = idempotencyKey,
                IdempotencyRequestHash = requestHash,
                CreatedAtUtc = now,
                StatusChangedAtUtc = now,
            };
            ApplyQuote(order, pricing.Quote!, now);
            db.Orders.Add(order);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Two copies of the same submit raced; the unique index let only one in.
                db.ChangeTracker.Clear();
                replay = await FindReplayAsync(db, idempotencyKey, requestHash, ct);
                if (replay is not null)
                    return replay;
                throw;
            }

            var saved = await LoadAsync(db, order.Id, ct);
            return Results.Created($"/api/orders/{order.Id}", saved!.ToResponse());
        })
        .WithName("CreateOrder");

        group.MapGet("/{id:guid}", async (Guid id, PizzaWizardDbContext db, CancellationToken ct) =>
        {
            var order = await LoadAsync(db, id, ct);
            return order is null ? OrderNotFound(id) : Results.Ok(order.ToResponse());
        })
        .WithName("GetOrder");

        // Replace the order's contents. Only allowed while NotStarted. Replaying the same PUT
        // gives the same result, so retries are safe.
        group.MapPut("/{id:guid}", async (
            Guid id,
            OrderRequest request,
            PizzaWizardDbContext db,
            OrderPricer pricer,
            CancellationToken ct) =>
        {
            var order = await db.Orders.WithDetails().FirstOrDefaultAsync(o => o.Id == id, ct);
            if (order is null)
                return OrderNotFound(id);
            if (!OrderStatusTransitions.IsCustomerModifiable(order.Status))
            {
                // A retried update whose first attempt was saved before the kitchen started the
                // order: the change is already in place, so say so instead of a misleading 409.
                if (MatchesStoredOrder(order, request))
                    return Results.Ok((await LoadAsync(db, id, ct))!.ToResponse());
                return Conflict($"This order is {order.Status} and can no longer be changed.");
            }

            var pricing = await pricer.PriceAsync(request, ct);
            if (!pricing.IsValid)
                return Results.ValidationProblem(pricing.Errors!);
            if (PriceChanged(request, pricing.Quote!) is { } priceChanged)
                return priceChanged;

            ApplyQuote(order, pricing.Quote!, DateTime.UtcNow);
            order.Version++;

            try
            {
                // Version is a concurrency token: if the kitchen started the order after we read
                // it, this update matches no row and nothing is saved.
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict("The order changed while you were updating it (it may have just been started). Fetch it again to see its current state.");
            }

            db.ChangeTracker.Clear();
            var saved = await LoadAsync(db, id, ct);
            return Results.Ok(saved!.ToResponse());
        })
        .WithName("UpdateOrder");

        // Cancel is a status change, not a delete: the order is kept with status Cancelled.
        group.MapPost("/{id:guid}/cancel", (Guid id, PizzaWizardDbContext db, CancellationToken ct) =>
            ChangeStatusAsync(db, id, OrderStatus.Cancelled, ct, forKitchen: false))
        .WithName("CancelOrder");

        return app;
    }

    /// <summary>
    /// Moves an order to <paramref name="target"/> if the transition is allowed. Asking for the
    /// status the order already has succeeds without changing anything, so retries are safe.
    /// </summary>
    /// <param name="forKitchen">Reply with the kitchen's view (no promo codes) rather than the customer's.</param>
    internal static async Task<IResult> ChangeStatusAsync(
        PizzaWizardDbContext db, Guid id, OrderStatus target, CancellationToken ct, bool forKitchen)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null)
            return OrderNotFound(id);

        if (order.Status != target)
        {
            if (!OrderStatusTransitions.CanTransition(order.Status, target))
            {
                return Conflict(target == OrderStatus.Cancelled
                    ? $"This order is {order.Status} and can no longer be cancelled."
                    : $"An order can't move from {order.Status} to {target}.");
            }

            var now = DateTime.UtcNow;
            order.Status = target;
            order.StatusChangedAtUtc = now;
            order.UpdatedAtUtc = now;
            order.Version++;

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Conflict("The order's status changed at the same moment (for example, the kitchen started it). Fetch it again to see its current state.");
            }
        }

        db.ChangeTracker.Clear();
        var saved = (await LoadAsync(db, id, ct))!;
        return forKitchen ? Results.Ok(saved.ToKitchenResponse()) : Results.Ok(saved.ToResponse());
    }

    internal static IQueryable<Order> WithDetails(this IQueryable<Order> orders) => orders
        .Include(o => o.LineItems).ThenInclude(l => l.Size)
        .Include(o => o.LineItems).ThenInclude(l => l.Toppings).ThenInclude(t => t.Topping)
        .Include(o => o.PromoCodes).ThenInclude(p => p.PromoCode)
        .AsSplitQuery();

    private static Task<Order?> LoadAsync(PizzaWizardDbContext db, Guid id, CancellationToken ct) =>
        db.Orders.AsNoTracking().WithDetails().FirstOrDefaultAsync(o => o.Id == id, ct);

    private static async Task<IResult?> FindReplayAsync(
        PizzaWizardDbContext db, string idempotencyKey, string requestHash, CancellationToken ct)
    {
        var existing = await db.Orders.AsNoTracking().WithDetails()
            .FirstOrDefaultAsync(o => o.IdempotencyKey == idempotencyKey, ct);
        if (existing is null)
            return null;

        if (existing.IdempotencyRequestHash != requestHash)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Idempotency-Key reused",
                detail: "This Idempotency-Key was already used for a different order. Use a new key for a new order.");
        }

        // Same request retried: hand back the order that was already created.
        return Results.Ok(existing.ToResponse());
    }

    private static string HashRequest(OrderRequest request) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));

    /// <summary>Copies a priced quote onto the order entity, replacing its contents.</summary>
    private static void ApplyQuote(Order order, OrderQuote quote, DateTime now)
    {
        order.LineItems.Clear();
        foreach (var line in quote.Lines)
        {
            order.LineItems.Add(new OrderLineItem
            {
                SizeId = line.SizeId,
                Quantity = line.Quantity,
                Position = line.Position,
                UnitPriceCents = line.UnitPriceCents,
                LineTotalCents = line.LineTotalCents,
                Toppings = line.Toppings.Select(t => new OrderLineItemTopping { ToppingId = t.Id }).ToList(),
            });
        }

        // Promo rows are keyed by (OrderId, Code), so update in place rather than delete and
        // re-add the same key in one save.
        var wanted = quote.Promos.ToDictionary(p => p.Code);
        order.PromoCodes.RemoveAll(p => !wanted.ContainsKey(p.Code));
        foreach (var promo in quote.Promos)
        {
            var existing = order.PromoCodes.FirstOrDefault(p => p.Code == promo.Code);
            if (existing is null)
                order.PromoCodes.Add(new OrderPromoCode { Code = promo.Code, DiscountCents = promo.DiscountCents });
            else
                existing.DiscountCents = promo.DiscountCents;
        }

        order.TipType = quote.TipType;
        order.TipValue = quote.TipValue;
        order.SubtotalCents = quote.SubtotalCents;
        order.DiscountCents = quote.DiscountCents;
        order.TaxCents = quote.TaxCents;
        order.TipCents = quote.TipCents;
        order.TotalCents = quote.TotalCents;
        order.UpdatedAtUtc = now;
    }

    /// <summary>
    /// The customer's total is computed in their browser from the price list. If the server's
    /// total differs (prices changed since the page loaded, or the client is wrong), refuse and
    /// send the correct quote back so the client can reload prices and show the new total.
    /// </summary>
    private static IResult? PriceChanged(OrderRequest request, OrderQuote quote)
    {
        if (request.ExpectedTotalCents is not long expected || expected == quote.TotalCents)
            return null;

        return Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            type: PriceChangedType,
            title: "Price changed",
            detail: $"The total for this order is now {Money.Format(quote.TotalCents)}, not {Money.Format(expected)}. " +
                    "Prices may have changed since the menu was loaded. Please review the new total.",
            extensions: new Dictionary<string, object?>
            {
                ["expectedTotalCents"] = expected,
                ["quote"] = quote.ToResponse(),
            });
    }

    /// <summary>
    /// True if the request asks for exactly what the order already contains: same pizzas in the same
    /// order, same toppings, tip and promo codes (compared the way the pricer normalises them).
    /// </summary>
    private static bool MatchesStoredOrder(Order order, OrderRequest request)
    {
        var requested = (request.LineItems ?? new List<LineItemRequest>())
            .Select(l => (
                SizeId: l?.SizeId?.Trim().ToLowerInvariant() ?? "",
                Quantity: l?.Quantity ?? 0,
                Toppings: string.Join(",", (l?.ToppingIds ?? new List<string>())
                    .Select(t => t?.Trim().ToLowerInvariant() ?? "")
                    .Order(StringComparer.Ordinal))))
            .ToList();
        var stored = order.LineItems.OrderBy(l => l.Position)
            .Select(l => (
                SizeId: l.SizeId,
                Quantity: l.Quantity,
                Toppings: string.Join(",", l.Toppings.Select(t => t.ToppingId).Order(StringComparer.Ordinal))))
            .ToList();
        if (!requested.SequenceEqual(stored))
            return false;

        var tip = request.Tip ?? new TipRequest(TipType.Amount, 0m);
        if (tip.Type != order.TipType || tip.Value != order.TipValue)
            return false;

        var requestedCodes = (request.PromoCodes ?? new List<string>())
            .Select(c => c?.Trim().ToUpperInvariant() ?? "")
            .Where(c => c.Length > 0)
            .Distinct()
            .Order(StringComparer.Ordinal);
        var storedCodes = order.PromoCodes.Select(p => p.Code).Order(StringComparer.Ordinal);
        return requestedCodes.SequenceEqual(storedCodes);
    }

    private static IResult OrderNotFound(Guid id) => Results.Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Order not found",
        detail: $"No order with ID {id}.");

    private static IResult Conflict(string detail) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Order can't be changed",
        detail: detail);
}

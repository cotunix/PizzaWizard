using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PizzaWizard.Contracts;
using PizzaWizard.Data;
using PizzaWizard.Models.Orders;
using Xunit.Abstractions;

namespace PizzaWizard.Tests.Api;

/// <summary>
/// The worst case for the order lifecycle: two writers read the order at the same instant, so
/// both pass the "is this allowed?" status check and both try to save. Only the Version
/// (optimistic concurrency) check can stop the second one. The races in OrderApiTests depend on
/// timing and usually resolve before this point; these tests force it every time.
/// </summary>
public class ConcurrencyTests(PizzaWizardApiFactory factory, ITestOutputHelper output)
    : IClassFixture<PizzaWizardApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HttpClient _client = factory.CreateClient();

    // ---- The database itself ----

    [Fact]
    public async Task A_save_based_on_a_stale_version_is_rejected_by_the_database()
    {
        var id = (await CreateOrder()).Id;

        using var scopeA = factory.Services.CreateScope();
        using var scopeB = factory.Services.CreateScope();
        var customerDb = scopeA.ServiceProvider.GetRequiredService<PizzaWizardDbContext>();
        var kitchenDb = scopeB.ServiceProvider.GetRequiredService<PizzaWizardDbContext>();

        // Both read version 0.
        var customersCopy = await customerDb.Orders.SingleAsync(o => o.Id == id);
        var kitchensCopy = await kitchenDb.Orders.SingleAsync(o => o.Id == id);
        Assert.Equal(customersCopy.Version, kitchensCopy.Version);

        customersCopy.Status = OrderStatus.Cancelled;
        customersCopy.Version++;
        await customerDb.SaveChangesAsync();

        kitchensCopy.Status = OrderStatus.Started;
        kitchensCopy.Version++;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => kitchenDb.SaveChangesAsync());

        Assert.Equal(OrderStatus.Cancelled, (await Get(id)).Status);
    }

    // ---- Through the API, with both requests reading before either writes ----

    [Fact]
    public async Task Cancel_and_kitchen_start_that_read_the_same_version_exactly_one_wins()
    {
        for (var run = 1; run <= 5; run++)
        {
            var order = await CreateOrder();

            var (cancel, start) = await RaceAsync(
                () => _client.PostAsync($"/api/orders/{order.Id}/cancel", null),
                () => SetStatus(order.Id, OrderStatus.Started));

            Assert.Equal(1, new[] { cancel, start }.Count(r => r.IsSuccessStatusCode));
            var loser = cancel.IsSuccessStatusCode ? start : cancel;
            Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
            Assert.Contains("changed at the same moment", await Detail(loser)); // the Version check caught it

            var final = await Get(order.Id);
            Assert.Equal(cancel.IsSuccessStatusCode ? OrderStatus.Cancelled : OrderStatus.Started, final.Status);
            Assert.Equal(order.Version + 1, final.Version); // exactly one write landed

            output.WriteLine($"Run {run}: cancel {(int)cancel.StatusCode}, kitchen start {(int)start.StatusCode} -> {final.Status} " +
                             $"(loser: \"{await Detail(loser)}\")");
        }
    }

    [Fact]
    public async Task Customer_change_and_kitchen_start_that_read_the_same_version_exactly_one_wins()
    {
        var change = new OrderRequest([new LineItemRequest("medium", 1, ["chicken"])], null, null); // $7.77

        for (var run = 1; run <= 5; run++)
        {
            var order = await CreateOrder();

            var (changed, start) = await RaceAsync(
                () => _client.PutAsJsonAsync($"/api/orders/{order.Id}", change, Json),
                () => SetStatus(order.Id, OrderStatus.Started));

            Assert.Equal(1, new[] { changed, start }.Count(r => r.IsSuccessStatusCode));
            var loser = changed.IsSuccessStatusCode ? start : changed;
            Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
            Assert.Contains(changed.IsSuccessStatusCode ? "changed at the same moment" : "changed while you were updating it",
                await Detail(loser));

            var final = await Get(order.Id);
            var changeIsStored = final.Totals.SubtotalCents == 777;
            // Each side's answer matches what's stored, and the losing write left no trace,
            // including the line items a failed change would have replaced.
            Assert.Equal(changed.IsSuccessStatusCode, changeIsStored);
            Assert.Equal(start.IsSuccessStatusCode, final.Status == OrderStatus.Started);
            Assert.Equal(changeIsStored ? 1 : 2, final.LineItems.Count);
            Assert.Equal(order.Version + 1, final.Version);

            output.WriteLine($"Run {run}: customer change {(int)changed.StatusCode}, kitchen start {(int)start.StatusCode} " +
                             $"-> {final.Status}, {(changeIsStored ? "changed order" : "original order")} (loser: \"{await Detail(loser)}\")");
        }
    }

    // ---- Helpers ----

    /// <summary>Sends both requests at once, holding each save until both have read the order.</summary>
    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> RaceAsync(
        Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        factory.SaveBarrier.Arm(participants: 2);
        try
        {
            var a = first();
            var b = second();
            await Task.WhenAll(a, b);
            return (await a, await b);
        }
        finally
        {
            factory.SaveBarrier.Disarm();
        }
    }

    private static readonly OrderRequest SampleOrder = new(
        [new LineItemRequest("large", 2, ["pepperoni", "bacon"]), new LineItemRequest("small", 1, [])],
        new TipRequest(TipType.Percent, 15m),
        ["SAVE5"]);

    private async Task<OrderResponse> CreateOrder()
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(SampleOrder, options: Json),
        };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await _client.SendAsync(message);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderResponse>(Json))!;
    }

    private async Task<OrderResponse> Get(Guid id) =>
        (await _client.GetFromJsonAsync<OrderResponse>($"/api/orders/{id}", Json))!;

    private Task<HttpResponseMessage> SetStatus(Guid id, OrderStatus status) =>
        _client.PutAsJsonAsync($"/api/kitchen/orders/{id}/status", new UpdateStatusRequest(status), Json);

    private static async Task<string> Detail(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() ?? "" : "";
    }
}

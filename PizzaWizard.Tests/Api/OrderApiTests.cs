using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PizzaWizard.Contracts;
using PizzaWizard.Models.Orders;

namespace PizzaWizard.Tests.Api;

/// <summary>End-to-end tests through HTTP: retries, lifecycle rules and races.</summary>
public class OrderApiTests(PizzaWizardApiFactory factory) : IClassFixture<PizzaWizardApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HttpClient _client = factory.CreateClient();

    private static OrderRequest SampleOrder() => new(
        [new LineItemRequest("large", 2, ["pepperoni", "bacon"]), new LineItemRequest("small", 1, [])],
        new TipRequest(TipType.Percent, 15m),
        ["SAVE5"]);

    // ---- Helpers ----

    private async Task<HttpResponseMessage> PostOrder(OrderRequest request, string? idempotencyKey)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(request, options: Json),
        };
        if (idempotencyKey is not null)
            message.Headers.Add("Idempotency-Key", idempotencyKey);
        return await _client.SendAsync(message);
    }

    private async Task<OrderResponse> CreateOrder(OrderRequest? request = null)
    {
        var response = await PostOrder(request ?? SampleOrder(), Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Read<OrderResponse>(response);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json))!;

    private Task<HttpResponseMessage> SetStatus(Guid id, OrderStatus status) =>
        _client.PutAsJsonAsync($"/api/kitchen/orders/{id}/status", new UpdateStatusRequest(status), Json);

    private Task<HttpResponseMessage> Cancel(Guid id) =>
        _client.PostAsync($"/api/orders/{id}/cancel", null);

    private async Task<OrderResponse> Get(Guid id) =>
        await Read<OrderResponse>(await _client.GetAsync($"/api/orders/{id}"));

    // ---- One source of truth for the total ----

    [Fact]
    public async Task Quoted_total_matches_the_total_charged_for_the_submitted_order()
    {
        var quoteResponse = await _client.PostAsJsonAsync("/api/orders/quote", SampleOrder(), Json);
        Assert.Equal(HttpStatusCode.OK, quoteResponse.StatusCode);
        var quote = await Read<QuoteResponse>(quoteResponse);

        var order = await CreateOrder();

        Assert.Equal(quote.Totals, order.Totals);
        Assert.Equal(34.98m, order.Totals.Total);
        Assert.Equal(3498, order.Totals.TotalCents);
        Assert.Equal(order.Totals, (await Get(order.Id)).Totals);
    }

    [Fact]
    public async Task Cents_fields_match_the_dollar_fields_and_add_up_exactly()
    {
        var order = await CreateOrder();
        var t = order.Totals;

        Assert.Equal(t.Subtotal * 100, t.SubtotalCents);
        Assert.Equal(t.Discount * 100, t.DiscountCents);
        Assert.Equal(t.Tax * 100, t.TaxCents);
        Assert.Equal(t.Tip * 100, t.TipCents);
        Assert.Equal(t.Total * 100, t.TotalCents);
        Assert.Equal(t.SubtotalCents - t.DiscountCents + t.TaxCents + t.TipCents, t.TotalCents);

        Assert.Equal(order.LineItems.Sum(l => l.LineTotalCents), t.SubtotalCents);
        Assert.All(order.LineItems, l => Assert.Equal(l.UnitPriceCents * l.Quantity, l.LineTotalCents));
        Assert.Equal(order.Promos.Sum(p => p.DiscountCents), t.DiscountCents);
    }

    [Fact]
    public async Task Menu_sends_base_prices_in_cents()
    {
        var menu = await Read<MenuResponse>(await _client.GetAsync("/api/menu"));

        Assert.Equal(
            new[] { ("small", 500L), ("medium", 700L), ("large", 1200L) },
            menu.Sizes.Select(s => (s.Id, s.BasePriceCents)).ToArray());
    }

    [Fact]
    public async Task Order_description_lists_quantity_size_and_toppings()
    {
        var order = await CreateOrder();

        Assert.Equal(
            "2 x Large pizza with Bacon, Pepperoni\n1 x Small pizza with no toppings",
            (await Get(order.Id)).Description);
    }

    // ---- Submitting and retries ----

    [Fact]
    public async Task Retrying_a_submit_with_the_same_key_returns_the_same_order()
    {
        var key = Guid.NewGuid().ToString();

        var first = await PostOrder(SampleOrder(), key);
        var retry = await PostOrder(SampleOrder(), key);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var firstOrder = await Read<OrderResponse>(first);
        Assert.Equal(firstOrder.Id, (await Read<OrderResponse>(retry)).Id);

        var all = await Read<List<OrderResponse>>(await _client.GetAsync("/api/kitchen/orders"));
        Assert.Single(all, o => o.Id == firstOrder.Id);
    }

    [Fact]
    public async Task Simultaneous_duplicate_submits_create_only_one_order()
    {
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostOrder(SampleOrder(), key)));

        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode, $"Got {(int)r.StatusCode}"));
        var ids = new HashSet<Guid>();
        foreach (var response in responses)
            ids.Add((await Read<OrderResponse>(response)).Id);
        Assert.Single(ids);
    }

    [Fact]
    public async Task Reusing_a_key_for_a_different_order_is_rejected()
    {
        var key = Guid.NewGuid().ToString();
        await PostOrder(SampleOrder(), key);

        var different = SampleOrder() with { PromoCodes = ["ILOVEPIZZA"] };
        var response = await PostOrder(different, key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Submitting_without_an_idempotency_key_is_rejected()
    {
        var response = await PostOrder(SampleOrder(), idempotencyKey: null);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Invalid_order_returns_a_clear_message_and_is_not_saved()
    {
        var bad = SampleOrder() with { PromoCodes = ["SAVE5", "ILOVEPIZZA"] };

        var response = await PostOrder(bad, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("can't be used together", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unknown_order_returns_404()
    {
        var response = await _client.GetAsync($"/api/orders/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- Update and cancel rules ----

    [Fact]
    public async Task Order_can_be_updated_while_not_started()
    {
        var order = await CreateOrder();
        var update = new OrderRequest([new LineItemRequest("medium", 1, ["chicken"])], null, null);

        var response = await _client.PutAsJsonAsync($"/api/orders/{order.Id}", update, Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await Read<OrderResponse>(response);
        Assert.Equal(7.77m, updated.Totals.Subtotal);
        Assert.Single(updated.LineItems);
        Assert.Empty(updated.Promos);
        Assert.True(updated.Version > order.Version);
    }

    [Fact]
    public async Task Order_cannot_be_updated_or_cancelled_once_started()
    {
        var order = await CreateOrder();
        Assert.Equal(HttpStatusCode.OK, (await SetStatus(order.Id, OrderStatus.Started)).StatusCode);

        var update = await _client.PutAsJsonAsync($"/api/orders/{order.Id}", SampleOrder(), Json);
        var cancel = await Cancel(order.Id);

        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        var current = await Get(order.Id);
        Assert.Equal(OrderStatus.Started, current.Status);
        Assert.Equal(order.Totals, current.Totals);
    }

    [Fact]
    public async Task Cancelling_twice_succeeds_and_a_cancelled_order_cannot_be_started()
    {
        var order = await CreateOrder();

        var first = await Cancel(order.Id);
        var retry = await Cancel(order.Id);
        var start = await SetStatus(order.Id, OrderStatus.Started);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, (await Get(order.Id)).Status);
    }

    // ---- Kitchen lifecycle ----

    [Fact]
    public async Task Kitchen_moves_an_order_through_each_status_in_order()
    {
        var order = await CreateOrder();

        foreach (var status in new[] { OrderStatus.Started, OrderStatus.ReadyForPickup, OrderStatus.Delivered })
        {
            Assert.Equal(HttpStatusCode.OK, (await SetStatus(order.Id, status)).StatusCode);
            Assert.Equal(status, (await Get(order.Id)).Status);
        }

        // Repeating the current status is a harmless retry; going backwards is not allowed.
        Assert.Equal(HttpStatusCode.OK, (await SetStatus(order.Id, OrderStatus.Delivered)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SetStatus(order.Id, OrderStatus.Started)).StatusCode);
    }

    [Fact]
    public async Task Kitchen_cannot_skip_statuses()
    {
        var order = await CreateOrder();

        var response = await SetStatus(order.Id, OrderStatus.Delivered);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(OrderStatus.NotStarted, (await Get(order.Id)).Status);
    }

    // ---- The race the brief asks about ----

    [Fact]
    public async Task When_cancel_and_kitchen_start_race_exactly_one_wins()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var order = await CreateOrder();

            var cancelTask = Cancel(order.Id);
            var startTask = SetStatus(order.Id, OrderStatus.Started);
            await Task.WhenAll(cancelTask, startTask);
            var cancel = await cancelTask;
            var start = await startTask;

            var winners = new[] { cancel, start }.Count(r => r.StatusCode == HttpStatusCode.OK);
            Assert.Equal(1, winners);
            Assert.Contains(HttpStatusCode.Conflict, new[] { cancel.StatusCode, start.StatusCode });

            var expected = cancel.StatusCode == HttpStatusCode.OK ? OrderStatus.Cancelled : OrderStatus.Started;
            Assert.Equal(expected, (await Get(order.Id)).Status);
        }
    }
}

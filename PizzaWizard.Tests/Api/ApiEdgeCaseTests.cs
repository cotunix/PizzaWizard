using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PizzaWizard.Contracts;
using PizzaWizard.Models.Orders;

namespace PizzaWizard.Tests.Api;

/// <summary>
/// Edge cases from the spec that aren't the happy path: retried updates, malformed input,
/// promo rules re-checked on update, limits, and unknown orders on every endpoint.
/// </summary>
public class ApiEdgeCaseTests(PizzaWizardApiFactory factory) : IClassFixture<PizzaWizardApiFactory>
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

    private static readonly OrderRequest Change = new([new LineItemRequest("medium", 1, ["chicken"])], null, null); // $7.77

    // ---- Retried updates ----

    [Fact]
    public async Task Sending_the_same_update_twice_gives_the_same_result()
    {
        var order = await CreateOrder();

        var first = await Update(order.Id, Change);
        var retry = await Update(order.Id, Change);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var a = await Read<OrderResponse>(first);
        var b = await Read<OrderResponse>(retry);
        Assert.Equal(a.Totals, b.Totals);
        Assert.Equal(a.Description, b.Description);
        Assert.Equal(777, (await Get(order.Id)).Totals.SubtotalCents);
    }

    [Fact]
    public async Task A_retried_update_after_the_kitchen_started_reports_success_if_the_change_was_saved()
    {
        var order = await CreateOrder();

        // The first update is saved, but the phone never sees the response.
        Assert.Equal(HttpStatusCode.OK, (await Update(order.Id, Change)).StatusCode);
        // The kitchen starts the order.
        Assert.Equal(HttpStatusCode.OK, (await SetStatus(order.Id, OrderStatus.Started)).StatusCode);

        // The phone retries the same update: the change is already in place, so it's told so.
        var retry = await Update(order.Id, Change);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var shown = await Read<OrderResponse>(retry);
        Assert.Equal(OrderStatus.Started, shown.Status);
        Assert.Equal(777, shown.Totals.SubtotalCents);

        // A genuinely new change after the kitchen started is still refused.
        var different = Change with { LineItems = [new LineItemRequest("large", 1, [])] };
        Assert.Equal(HttpStatusCode.Conflict, (await Update(order.Id, different)).StatusCode);
        Assert.Equal(777, (await Get(order.Id)).Totals.SubtotalCents);
    }

    // ---- Malformed input ----

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("""{ "lineItems": "nope" }""")]
    [InlineData("""{ "lineItems": [ { "sizeId": "large", "quantity": "two", "toppingIds": [] } ] }""")]
    [InlineData("""{ "lineItems": [ { "sizeId": "large", "quantity": 1, "toppingIds": [] } ], "tip": { "type": "None", "value": 0 } }""")]
    [InlineData("""{ "lineItems": [ { "sizeId": "large", "quantity": 1, "toppingIds": [] } ], "tip": { "type": "Amount", "value": "lots" } }""")]
    public async Task Malformed_order_requests_get_400_and_save_nothing(string body)
    {
        var before = await CountOrders();

        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await _client.SendAsync(message);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await CountOrders());
    }

    [Theory]
    [InlineData("""{ "status": "Cooking" }""")]
    [InlineData("""{ "status": 99 }""")]
    [InlineData("not json")]
    public async Task Malformed_kitchen_status_requests_get_400_and_change_nothing(string body)
    {
        var order = await CreateOrder();

        var response = await _client.PutAsync(
            $"/api/kitchen/orders/{order.Id}/status",
            new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(OrderStatus.NotStarted, (await Get(order.Id)).Status);
    }

    // ---- Promo rules are re-checked on update ----

    [Fact]
    public async Task An_update_that_drops_below_20_dollars_keeps_SAVE5_but_stops_applying_it()
    {
        var order = await CreateOrder();
        Assert.Equal(500, order.Totals.DiscountCents);

        var smaller = new OrderRequest([new LineItemRequest("small", 1, [])], null, ["SAVE5"]);
        var response = await Update(order.Id, smaller);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await Read<OrderResponse>(response);
        var promo = Assert.Single(updated.Promos);
        Assert.Equal("SAVE5", promo.Code);
        Assert.False(promo.Applied);
        Assert.Equal("SAVE5 needs an order over $20.00 before tax, so it wasn't applied.", promo.Message);
        Assert.Equal(0, updated.Totals.DiscountCents);
        Assert.Equal(500 + 33, updated.Totals.TotalCents); // $5.00 + 6.5% tax (32.5 cents rounds up to 33)

        // The explanation is kept with the order, not just returned once.
        var stored = Assert.Single((await Get(order.Id)).Promos);
        Assert.Equal(promo.Message, stored.Message);
    }

    [Fact]
    public async Task An_update_with_conflicting_promo_codes_is_refused_and_the_order_is_unchanged()
    {
        var order = await CreateOrder();

        var conflicting = SampleOrder() with { PromoCodes = ["SAVE5", "ILOVEPIZZA"] };
        var response = await Update(order.Id, conflicting);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("can't be used together", await response.Content.ReadAsStringAsync());
        var current = await Get(order.Id);
        Assert.Equal(order.Totals, current.Totals);
        Assert.Equal(order.Version, current.Version);
    }

    // ---- Limits and unknown orders ----

    [Fact]
    public async Task Fifty_line_items_are_accepted_and_fifty_one_are_refused()
    {
        static OrderRequest WithLines(int count) => new(
            Enumerable.Range(0, count).Select(_ => new LineItemRequest("small", 1, [])).ToList(), null, null);

        var fifty = await Submit(WithLines(50));
        var fiftyOne = await Submit(WithLines(51));

        Assert.Equal(HttpStatusCode.Created, fifty.StatusCode);
        Assert.Equal(50, (await Read<OrderResponse>(fifty)).LineItems.Count);
        Assert.Equal(HttpStatusCode.BadRequest, fiftyOne.StatusCode);
        Assert.Contains("at most 50 line items", await fiftyOne.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Every_endpoint_returns_404_for_an_unknown_order()
    {
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/orders/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Update(id, Change)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync($"/api/orders/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetStatus(id, OrderStatus.Started)).StatusCode);
    }

    // ---- Promo codes stay private ----

    [Fact]
    public async Task Kitchen_responses_never_include_promo_codes()
    {
        var order = await CreateOrder(); // uses SAVE5

        var list = await _client.GetStringAsync("/api/kitchen/orders");
        var started = await SetStatus(order.Id, OrderStatus.Started);
        var startedBody = await started.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        foreach (var body in new[] { list, startedBody })
        {
            Assert.DoesNotContain("SAVE5", body);
            Assert.DoesNotContain("promos", body, StringComparison.OrdinalIgnoreCase);
        }

        // The customer's own view of their order still shows the code they used.
        Assert.Equal("SAVE5", Assert.Single((await Get(order.Id)).Promos).Code);
    }

    // ---- Helpers ----

    private async Task<HttpResponseMessage> Submit(OrderRequest request)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(request, options: Json),
        };
        message.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await _client.SendAsync(message);
    }

    private async Task<OrderResponse> CreateOrder()
    {
        var response = await Submit(SampleOrder());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Read<OrderResponse>(response);
    }

    private Task<HttpResponseMessage> Update(Guid id, OrderRequest request) =>
        _client.PutAsJsonAsync($"/api/orders/{id}", request, Json);

    private Task<HttpResponseMessage> SetStatus(Guid id, OrderStatus status) =>
        _client.PutAsJsonAsync($"/api/kitchen/orders/{id}/status", new UpdateStatusRequest(status), Json);

    private async Task<OrderResponse> Get(Guid id) =>
        (await _client.GetFromJsonAsync<OrderResponse>($"/api/orders/{id}", Json))!;

    private async Task<int> CountOrders() =>
        (await _client.GetFromJsonAsync<List<KitchenOrderResponse>>("/api/kitchen/orders", Json))!.Count;

    private static async Task<T> Read<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json))!;
}

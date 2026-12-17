using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PizzaWizard.Contracts;
using PizzaWizard.Models.Orders;
using Xunit.Abstractions;

namespace PizzaWizard.Tests.Api;

/// <summary>End-to-end tests through HTTP: retries, lifecycle rules and races.</summary>
public class OrderApiTests(PizzaWizardApiFactory factory, ITestOutputHelper output) : IClassFixture<PizzaWizardApiFactory>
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

    // ---- Price list and submit-time price check ----

    [Fact]
    public async Task Menu_includes_everything_needed_to_price_an_order_and_supports_etags()
    {
        var first = await _client.GetAsync("/api/menu");
        var menu = await Read<MenuResponse>(first);

        Assert.Equal(6.5m, menu.TaxPercent);
        Assert.Equal(100, menu.Limits.MaxQuantityPerLine);
        Assert.Equal(100_000, menu.Limits.MaxTipAmountCents);
        Assert.False(string.IsNullOrEmpty(menu.PricingVersion));
        Assert.Equal(new[] { 8m, 11m }, menu.ToppingCategories.Select(c => c.PricePercentOfBase).ToArray());

        var etag = first.Headers.ETag;
        Assert.NotNull(etag);
        using var recheck = new HttpRequestMessage(HttpMethod.Get, "/api/menu");
        recheck.Headers.IfNoneMatch.Add(etag!);
        var notModified = await _client.SendAsync(recheck);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
    }

    [Fact]
    public async Task Promo_code_rules_are_looked_up_one_at_a_time()
    {
        var found = await _client.GetAsync("/api/promo-codes/save5");
        var missing = await _client.GetAsync("/api/promo-codes/NOPE");

        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var rule = await Read<PromoRuleResponse>(found);
        Assert.Equal("SAVE5", rule.Code);
        Assert.Equal(500, rule.DiscountAmountCents);
        Assert.Equal(2000, rule.MinimumSubtotalExclusiveCents);
        Assert.Equal("order-discount", rule.ExclusivityGroup);

        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("'NOPE' is not a valid promo code.", await missing.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Submit_with_the_correct_expected_total_is_accepted()
    {
        var response = await PostOrder(SampleOrder() with { ExpectedTotalCents = 3498 }, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(3498, (await Read<OrderResponse>(response)).Totals.TotalCents);
    }

    [Fact]
    public async Task Submit_with_a_stale_total_is_refused_saves_nothing_and_returns_the_correct_quote()
    {
        var key = Guid.NewGuid().ToString();

        var stale = await PostOrder(SampleOrder() with { ExpectedTotalCents = 3000 }, key);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var problem = JsonDocument.Parse(await stale.Content.ReadAsStringAsync()))
        {
            Assert.Equal("/problems/price-changed", problem.RootElement.GetProperty("type").GetString());
            Assert.Equal(3000, problem.RootElement.GetProperty("expectedTotalCents").GetInt64());
            Assert.Equal(3498, problem.RootElement.GetProperty("quote").GetProperty("totals").GetProperty("totalCents").GetInt64());
        }

        // Nothing was created under that key: submitting again with the right total creates the order now.
        var retry = await PostOrder(SampleOrder() with { ExpectedTotalCents = 3498 }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var replayOfStaleKey = await PostOrder(SampleOrder() with { ExpectedTotalCents = 3498 }, key);
        Assert.Equal(HttpStatusCode.Created, replayOfStaleKey.StatusCode);
    }

    [Fact]
    public async Task Update_with_a_stale_total_is_refused_and_leaves_the_order_unchanged()
    {
        var order = await CreateOrder();
        var update = new OrderRequest([new LineItemRequest("medium", 1, ["chicken"])], null, null, ExpectedTotalCents: 1);

        var response = await _client.PutAsJsonAsync($"/api/orders/{order.Id}", update, Json);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("/problems/price-changed", await response.Content.ReadAsStringAsync());
        var current = await Get(order.Id);
        Assert.Equal(order.Totals, current.Totals);
        Assert.Equal(order.Version, current.Version);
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

        var all = await Read<List<KitchenOrderResponse>>(await _client.GetAsync("/api/kitchen/orders"));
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

        // A real change (not a repeat of what's stored, which counts as a harmless retry).
        var change = new OrderRequest([new LineItemRequest("medium", 1, ["chicken"])], null, null);
        var update = await _client.PutAsJsonAsync($"/api/orders/{order.Id}", change, Json);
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
            var final = (await Get(order.Id)).Status;
            Assert.Equal(expected, final);
            output.WriteLine($"Run {attempt + 1,2}: cancel {(int)cancel.StatusCode}, kitchen start {(int)start.StatusCode} -> {final}");
        }
    }

    [Fact]
    public async Task When_a_customer_change_and_kitchen_start_race_both_sides_are_told_the_truth()
    {
        // Possible outcomes, all correct:
        //  - change saved first, then the kitchen starts the changed order: both 200
        //  - kitchen starts first: the change is refused (409) and the original order is made
        //  - both read the same version: one save wins, the other gets 409
        // What must never happen: a side is told it succeeded but its write isn't what's stored,
        // or a change lands on an order the kitchen has already started.
        var change = new OrderRequest([new LineItemRequest("medium", 1, ["chicken"])], null, null); // $7.77

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var order = await CreateOrder(); // $33.56 subtotal

            var changeTask = _client.PutAsJsonAsync($"/api/orders/{order.Id}", change, Json);
            var startTask = SetStatus(order.Id, OrderStatus.Started);
            await Task.WhenAll(changeTask, startTask);
            var changed = await changeTask;
            var start = await startTask;

            Assert.Contains(changed.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            Assert.Contains(start.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            Assert.True(changed.IsSuccessStatusCode || start.IsSuccessStatusCode, "At least one side must win.");

            var final = await Get(order.Id);
            var changeIsStored = final.Totals.SubtotalCents == 777;

            // The customer's change is stored if and only if they were told it was saved.
            Assert.Equal(changed.IsSuccessStatusCode, changeIsStored);
            // The order is Started if and only if the kitchen was told it was.
            Assert.Equal(start.IsSuccessStatusCode, final.Status == OrderStatus.Started);
            // Once Started, nothing else was written: the start was the order's last change.
            if (final.Status == OrderStatus.Started)
                Assert.Equal(final.StatusChangedAtUtc, final.UpdatedAtUtc);

            output.WriteLine($"Run {attempt + 1,2}: customer change {(int)changed.StatusCode}, kitchen start {(int)start.StatusCode} " +
                             $"-> {final.Status}, {(changeIsStored ? "changed order" : "original order")}");
        }
    }
}

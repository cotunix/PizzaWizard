using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PizzaWizard.Contracts;
using PizzaWizard.Data;
using PizzaWizard.Models.Orders;

namespace PizzaWizard.Tests.Api;

/// <summary>
/// The database is the only source of prices, tax included. These tests change the tax rate in the
/// LocationTaxRates table while the service is running, the automated version of changing a price
/// while a customer has the order builder open. They use their own database, so the change can't
/// affect other tests.
/// </summary>
public class PriceChangeTests(PizzaWizardApiFactory factory) : IClassFixture<PizzaWizardApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HttpClient _client = factory.CreateClient();

    // The README's worked example: $34.98 at 6.5% tax.
    private static OrderRequest SampleOrder(long? expectedTotalCents) => new(
        [new LineItemRequest("large", 2, ["pepperoni", "bacon"]), new LineItemRequest("small", 1, [])],
        new TipRequest(TipType.Percent, 15m),
        ["SAVE5"],
        expectedTotalCents);

    [Fact]
    public async Task Tax_rate_comes_from_the_database_and_a_change_is_caught_at_submit()
    {
        var before = await Read<MenuResponse>(await _client.GetAsync("/api/menu"));
        Assert.Equal(6.5m, before.TaxPercent);

        await SetTaxPercent(8m);
        try
        {
            // The price list reflects the new rate, with a new version.
            var after = await Read<MenuResponse>(await _client.GetAsync("/api/menu"));
            Assert.Equal(8m, after.TaxPercent);
            Assert.NotEqual(before.PricingVersion, after.PricingVersion);

            // A customer who built the order at 6.5% ($34.98) is refused and told the new total.
            // At 8%: $28.56 after discount + $2.28 tax + 15% tip on $30.84 ($4.63) = $35.47.
            var stale = await Submit(SampleOrder(expectedTotalCents: 3498));
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            using (var problem = JsonDocument.Parse(await stale.Content.ReadAsStringAsync()))
            {
                Assert.Equal("/problems/price-changed", problem.RootElement.GetProperty("type").GetString());
                var totals = problem.RootElement.GetProperty("quote").GetProperty("totals");
                Assert.Equal(228, totals.GetProperty("taxCents").GetInt64());
                Assert.Equal(3547, totals.GetProperty("totalCents").GetInt64());
            }

            // Accepting the new total places the order at the new price.
            var accepted = await Submit(SampleOrder(expectedTotalCents: 3547));
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
            Assert.Equal(3547, (await Read<OrderResponse>(accepted)).Totals.TotalCents);
        }
        finally
        {
            await SetTaxPercent(6.5m);
        }
    }

    [Fact]
    public async Task A_retried_submit_after_a_price_change_returns_the_order_already_placed()
    {
        // The first submit succeeds but the phone never sees the response. Prices then change, and
        // the phone retries the same request with the same key. The customer must get their order
        // back, at the price they agreed to, not a "price changed" error for an order that exists.
        var key = Guid.NewGuid().ToString();
        var first = await Submit(SampleOrder(expectedTotalCents: 3498), key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var placed = await Read<OrderResponse>(first);

        await SetTaxPercent(8m);
        try
        {
            var retry = await Submit(SampleOrder(expectedTotalCents: 3498), key);

            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            var returned = await Read<OrderResponse>(retry);
            Assert.Equal(placed.Id, returned.Id);
            Assert.Equal(3498, returned.Totals.TotalCents);
        }
        finally
        {
            await SetTaxPercent(6.5m);
        }
    }

    private async Task SetTaxPercent(decimal percent)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PizzaWizardDbContext>();
        var rate = await db.LocationTaxRates.SingleAsync(t => t.LocationId == "main");
        rate.TaxPercent = percent;
        await db.SaveChangesAsync();
    }

    private async Task<HttpResponseMessage> Submit(OrderRequest request, string? idempotencyKey = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(request, options: Json),
        };
        message.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());
        return await _client.SendAsync(message);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json))!;
}

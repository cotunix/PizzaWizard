# PizzaWizard

A pizza order builder and the order service it talks to, built for the *Pizza-Driven Development* take-home.

**Time spent:** 3 hours on the code and testing, plus about 15 minutes polishing this README.

| Part | What it is | Where |
|---|---|---|
| **Order service** | ASP.NET Core minimal API, EF Core, SQLite | repo root (`PizzaWizard.csproj`) |
| **Order builder** | Static HTML/JS web UI served by its own small ASP.NET Core process | `PizzaWizard.Web/` |
| **Kitchen console** | Console app for the restaurant side: advances orders with a key press | `PizzaWizard.Kitchen/` |
| **Tests** | xUnit: pricing and status unit tests, plus HTTP tests against the real API. Node tests for the browser's pricing code | `PizzaWizard.Tests/`, `PizzaWizard.Web/tests/` |

The builder, the kitchen console and the service are separate processes that talk only over HTTP. The builder loads the price list once and prices orders in the browser as the customer edits them; the service prices every order again at submit and refuses if the totals differ (see [the design write-up](#money-and-where-pricing-lives)).

## Running it

Requires the .NET 11 SDK. Nothing else: the SQLite database is created and seeded with the menu on first start.

**Start everything (Windows):**
```
run
```
**Start everything (macOS/Linux):**
```
./run.sh
```

Both scripts:
1. Build the solution.
2. Start the order service on **http://localhost:5135** and the order builder on **http://localhost:5200** in the background, with their output going to `logs/api.log` and `logs/web.log`.
3. Open the order builder in your browser.
4. Run the **kitchen console** in the terminal.

Press **Q** in the kitchen console (or Ctrl+C) to stop all three. Add `-NoKitchen` (Windows) or `--no-kitchen` (macOS/Linux) to run just the service and the builder.

To start them separately instead, use three terminals: `dotnet run` in the repo root, `dotnet run --project PizzaWizard.Web`, and `dotnet run --project PizzaWizard.Kitchen`.

**Run the tests:**
```
dotnet test PizzaWizard.slnx
node --test PizzaWizard.Web/tests/pricing.test.mjs
```
The second command tests the browser's copy of the pricing rules and needs Node.js 18 or later. It checks the same shared test cases as the C# tests (see [Tests](#tests)).

The database file is `pizzawizard.db` in the repo root. Delete it to start fresh. The schema is created with `EnsureCreated` rather than migrations, so after a model change you must delete the file.

## Order service API

Every amount in a response is sent twice: in dollars with two decimal places for display (`total: 34.98`), and as whole cents for arithmetic (`totalCents: 3498`). Clients should only ever do math on the cents fields, because JavaScript numbers can't represent most decimal fractions exactly. Errors use RFC 7807 problem details; validation errors list a message per field, for example `"lineItems[0].quantity": ["Quantity must be between 1 and 100."]`. `PizzaWizard.http` has a runnable version of every request below.

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/menu` | The price list: sizes, topping categories and toppings, tax rate, limits and a `pricingVersion`. Sent with an `ETag`, so rechecking it costs a `304` |
| GET | `/api/promo-codes/{code}` | One promo code's rule (discount, minimum, exclusivity group), or `404` |
| POST | `/api/orders/quote` | Price a draft order without saving it. Available for API clients; the web UI prices locally instead |
| POST | `/api/orders` | Submit an order. Requires an `Idempotency-Key` header |
| GET | `/api/orders/{id}` | The order, its status, description and charged totals |
| PUT | `/api/orders/{id}` | Replace the order's contents. Only while `NotStarted` |
| POST | `/api/orders/{id}/cancel` | Cancel. Only while `NotStarted` |
| GET | `/api/kitchen/orders?status=NotStarted` | Restaurant: list orders (status filter optional). The kitchen's view of an order leaves out promo codes |
| PUT | `/api/kitchen/orders/{id}/status` | Restaurant: move an order to its next status. Replies with the kitchen's view (no promo codes) |

**Submit an order**
```http
POST /api/orders
Content-Type: application/json
Idempotency-Key: 6f1c0a3e-2b7d-4c55-9a41-0d2e8f7b1c10

{
  "lineItems": [
    { "sizeId": "large", "quantity": 2, "toppingIds": ["pepperoni", "bacon"] },
    { "sizeId": "small", "quantity": 1, "toppingIds": [] }
  ],
  "tip": { "type": "Percent", "value": 15 },
  "promoCodes": ["SAVE5"]
}
```
Returns `201 Created` with the order:
```json
{
  "id": "a8c9ccc3-7342-4008-b369-b5887408dff1",
  "status": "NotStarted",
  "version": 0,
  "lineItems": [
    { "sizeId": "large", "sizeName": "Large", "quantity": 2,
      "toppings": [{ "id": "bacon", "name": "Bacon" }, { "id": "pepperoni", "name": "Pepperoni" }],
      "unitPrice": 14.28, "lineTotal": 28.56, "unitPriceCents": 1428, "lineTotalCents": 2856,
      "description": "2 x Large pizza with Bacon, Pepperoni" },
    { "sizeId": "small", "sizeName": "Small", "quantity": 1, "toppings": [],
      "unitPrice": 5.00, "lineTotal": 5.00, "unitPriceCents": 500, "lineTotalCents": 500,
      "description": "1 x Small pizza with no toppings" }
  ],
  "promos": [{ "code": "SAVE5", "applied": true, "discount": 5.00, "discountCents": 500, "message": null }],
  "tip": { "type": "Percent", "value": 15 },
  "totals": {
    "subtotal": 33.56, "discount": 5.00, "tax": 1.86, "tip": 4.56, "total": 34.98,
    "subtotalCents": 3356, "discountCents": 500, "taxCents": 186, "tipCents": 456, "totalCents": 3498
  },
  "description": "2 x Large pizza with Bacon, Pepperoni\n1 x Small pizza with no toppings",
  "createdAtUtc": "...", "updatedAtUtc": "...", "statusChangedAtUtc": "..."
}
```
Sending the same request again with the same key returns `200 OK` and the same order. Reusing the key with a different body returns `422`. A missing key returns `400`.

**Price check at submit:** the request may include `"expectedTotalCents": 3498`, the total the customer was shown. The web UI always sends it. If the server's total for the order is different, it saves nothing and returns `409` with type `/problems/price-changed`, the expected total, and the server's full quote:
```json
{
  "type": "/problems/price-changed",
  "title": "Price changed",
  "status": 409,
  "detail": "The total for this order is now $37.89, not $34.98. Prices may have changed since the menu was loaded. Please review the new total.",
  "expectedTotalCents": 3498,
  "quote": { "lineItems": [ ... ], "totals": { "totalCents": 3789, ... } }
}
```
The idempotency key isn't used up by a refused submit.

**Quote, update:** same body as submit. Quote needs no key and saves nothing. Update replaces the whole order, applies the same `expectedTotalCents` check, and returns `409` once the kitchen has started it (unless it's a retry of a change that was already saved; see [Order lifecycle](#order-lifecycle)).

**Advance status (restaurant)**
```http
PUT /api/kitchen/orders/{id}/status
Content-Type: application/json

{ "status": "Started" }
```
Allowed moves: `NotStarted → Started → ReadyForPickup → Delivered`, plus `NotStarted → Cancelled`. Anything else returns `409`. Asking for the status the order already has returns `200` and changes nothing, so retries are safe.

**How the restaurant side is simulated:** with the **kitchen console** (`PizzaWizard.Kitchen`), which the run scripts start in your terminal. It's an ordinary client of the order service: it lists the active orders, oldest first, numbered 1–9, and refreshes every 2 seconds.

```
Key Placed    Order     Status                 Total  Press key to    Pizzas
[1] 12:41 PM  a8c9ccc3  Not started           $34.98  start           2 x Large pizza with Bacon, Pepperoni
                                                                      1 x Small pizza with no toppings
[2] 12:43 PM  71208a8e  Started                $5.33  mark ready      1 x Small pizza with no toppings
```

| Key | Does |
|---|---|
| **1–9** | Move that order to its next status (Not started → Started → Ready for pickup → Delivered) |
| **F** | Show or hide recently delivered and cancelled orders |
| **R** | Refresh now |
| **Q** | Quit (the run scripts then stop the service and the builder too) |

If the customer cancelled an order since the last refresh, pressing its key shows the service's `409` message instead of starting it. You can also call the endpoint above directly, for example from `PizzaWizard.http`. The customer web UI deliberately has no kitchen page or link: the kitchen sees every order, so it doesn't belong on the customer site.

## Assumptions

Each place the requirements left open, and what I decided.

**Pricing**
1. **Money is stored and calculated as whole cents.** I stored money as an integer number of cents because of SQLite's limitations (see the design write-up), and I pass the cents values through the API as well, so any calculation a client does is on whole numbers rather than dollar amounts that could pick up rounding errors.
2. **Fractional cents are rounded to the nearest whole cent, with exact halves rounded up.** Only percentages produce fractions of a cent (topping prices, ILOVEPIZZA, tax, a percentage tip). Each amount is rounded once, on its own, and the rounded amounts are then added up to make the total. Adding everything first and rounding at the end could leave a receipt whose lines don't add up to its total.
3. **Each topping is priced separately and rounded per topping**, as its category's percent of that pizza's base price. All current toppings come to whole cents anyway, so this only matters for future menu items.
4. **A topping can be added at most once per pizza.** There is no "double pepperoni"; asking for a topping twice is an error.
5. **"Tax is 6.5% of the total order" means the subtotal after discounts.** Tax is not charged on the tip.
6. **"Tip as a percentage of the total bill" means after discount and tax.** The tip itself is not taxed or discounted. There is no separate "no tip" option: the tip is always a dollar amount or a percentage, starting at $0.00 (or 0% if the customer switches to percent). A request with no tip is treated as a $0.00 tip.
7. **ILOVEPIZZA** takes 10% off the subtotal of the pizzas (before tax).
8. **SAVE5's "over $20" is strict and uses the subtotal before any discount and before tax.** Exactly $20.00 does not qualify.
9. **SAVE5 on an order of $20 or less is accepted but not applied**, and the quote says why. It is not an error, because the order may grow past $20 as the customer keeps building it, and it is checked again on every change, on submit and on update.
10. **Entering both SAVE5 and ILOVEPIZZA is an error**, rather than silently picking the better one. The customer is told to choose one.
11. **A discount can never take the order below $0.**
12. **Promo codes ignore case and surrounding spaces; entering the same code twice counts once.** An unknown code is an error.
13. **Limits:** 1 to 100 pizzas per line item, up to 50 line items, tip from $0 to $1,000 in whole cents, or 0% to 100%. Negative values are rejected.
14. **The database is the single source of truth for pricing, tax included.** Sizes, topping categories, toppings, promo codes and the tax rate are all database rows. Tax started out as a setting in `appsettings.json` while every other price lived in the database. I regarded that as bad practice: pricing had two sources of truth, and changing the tax rate meant a config edit and a restart instead of a data change. So I moved it into the database, in a `LocationTaxRates` table. The spec says not to implement multiple locations, but a table keyed by location makes sense for tax and allows for that extensibility down the line. I named it so a developer can see at a glance that it only holds tax, not general location information. There's one row (`main`), and the `Pricing:LocationId` setting says which row this service uses. The validation limits (quantity, number of line items, tip caps) aren't prices, so they stay in `appsettings.json`.
15. **Promo codes, sizes and toppings can be switched off.** Promo codes presumably won't be used forever, so each one has an `IsActive` flag that lets the restaurant disable it down the line, or reactivate it, without deleting it. Sizes and toppings have the same flag. An inactive item can't be ordered, and old orders that used it are unaffected.

**Orders and lifecycle**

16. **Cancelled is a fifth status.** The spec lists four statuses, but I added Cancelled rather than deleting a cancelled order. Retries are explicitly mentioned in the spec, and deleting would fit badly with them: a retried cancel would try to delete an order that no longer exists, and a customer who hit a timeout couldn't refresh and see that their order really was cancelled. Keeping the order with a Cancelled status means a repeated cancel is safe (it just returns the cancelled order) and leaves a clear record.
17. **Status only moves forward, one step at a time:** Not Started → Started → Ready for Pickup → Delivered. The kitchen can't skip a step or go back.
18. **Updating an order replaces its entire contents** (PUT with the full order) and re-prices it with the current menu.
19. **Totals are fixed when the order is submitted or updated.** Reading an order returns those stored totals; it is never re-priced.
20. **A customer is never charged a total they weren't shown.** If prices changed after the page loaded, the submit is refused, and the page reloads prices and shows the new total for the customer to accept by submitting again. (An API client that leaves out `expectedTotalCents` is simply charged the current price.)
21. **Promo codes aren't published.** The price list doesn't include them; each code is looked up when the customer applies it, so the list of valid codes can't be read from the menu. Codes could still be guessed one at a time; rate limiting is on the cut list.
22. **The order ID is what lets someone see or change an order.** There are no customer accounts (per the brief), so anyone with the ID can see, change or cancel that order. IDs are random GUIDs, so they can't be guessed.
23. **The kitchen endpoints have no authentication**, per the brief. To limit what that exposes, the kitchen's view of an order leaves out promo codes (the kitchen doesn't need them to make pizzas), and the customer site doesn't link to anything kitchen-related. Promo codes are never shown to a customer unless they typed them in: the price list doesn't include them, the page's code doesn't contain any, and each code is looked up only when entered. **This is not real protection:** the kitchen list still exposes every order ID, and an order ID is enough to read that order, codes included, through the customer endpoint. The fix is authentication for the kitchen endpoints, which is on the cut list.
24. **Description format:** one line per line item, like `2 x Large pizza with Bacon, Pepperoni`. Toppings are listed alphabetically, and a pizza without toppings says `with no toppings`.
25. **Idempotency keys never expire.** Fine for this exercise; see the cut list.

## Design write-up

### Money and where pricing lives

**Representation.** I hold money as integer cents (`long`) everywhere it is stored or added. Percentages are `decimal`. The only conversion back to whole cents is `Money.PercentOf`, which rounds to the nearest cent with halves rounded up. Converting to dollars happens only at the API boundary, and the API sends every amount in both forms: dollars for display and integer cents for arithmetic. The web UI reads only the cents fields and divides by 100 only to format them for display. So there is no floating-point arithmetic on money anywhere, in the service or the UI, and a future client that does add things up (for example, summing line items) gets exact results.

**Why integer cents rather than `decimal` in the database:** this was down to SQLite's limitations. C#'s `decimal` is exact, but SQLite has no decimal type, so EF Core stores `decimal` as TEXT, and SQL can't compare, sort or sum amounts correctly. Integer cents are native to SQLite and exact. A side benefit is that a `long` can't hold a fraction of a cent, so every percentage has to go through the one rounding function before it can be stored. On a database with a real decimal type, I'd have been just as happy with `decimal(10,2)`.

**Calculation.** A single function, `OrderPricer.Calculate`, validates the order and prices it, in this order:
1. Each pizza: base price plus each topping's percentage, then multiplied by quantity.
2. Subtotal.
3. Discounts, each capped so the order can't go below $0.
4. Tax on the discounted subtotal.
5. Tip.
6. Total.

`Calculate` is a pure function of the order, the menu, the promo codes, the tax rate and the limits. It doesn't touch the database, so it can be tested on its own.

**It runs in both places: the browser for the running total, and the server as the authority.**

My first version priced only on the server: the builder asked the service for a new price (`POST /api/orders/quote`) after every change. I decided this was a poorly scalable solution. The load grows with every click from every customer, so a busy evening of people toggling toppings turns into a flood of pricing requests, and if the service slows down, every customer's running total stalls with it. Instead, I had the front end calculate the price itself and submit what it calculated, and the service verifies it:

1. **The builder loads the price list once** (`GET /api/menu`): sizes, topping percentages, tax rate and limits. When a customer applies a promo code, that one code's rule is fetched (`GET /api/promo-codes/{code}`).
2. **It prices the order in the browser** with `pricing.js`, a line-by-line mirror of `OrderPricer.Calculate`: same steps, same per-step rounding, same validation messages. Money is integer cents, and percentages use exact integer arithmetic (JavaScript `BigInt`) rather than floating point. Editing an order makes no network requests at all.
3. **The server prices the order again at submit (and update) and checks it.** The builder sends the total it showed as `expectedTotalCents`. If the server's total is different, nothing is saved and the response is `409 price-changed` with the correct quote. The builder then reloads the price list and promo rules, re-renders everything (size labels, topping percentages, line prices, totals) and shows a notice with the old and new totals. The customer accepts the new total by pressing the button again.
4. **Stale tabs refresh themselves, and the customer has to acknowledge any change.** When the customer comes back to a tab that has been open for more than 5 minutes, the builder rechecks the price list. Because the menu is served with an `ETag`, that recheck is a `304 Not Modified` with no body unless prices actually changed. If the total did change, the page shows the old and new totals and disables Place order until the customer presses "OK, I've reviewed the new total", so a new price can never slip through unnoticed. The web UI also serves its pages and scripts with `Cache-Control: no-cache`, so the browser never keeps running an old copy of the pricing code after an update.

**Why this is safe with two implementations.** The server is still the only thing that decides what's charged; a wrong or tampered browser can only make a submit fail, never change a price. The risk of two copies is that they drift apart, so customers see refusals. That's covered by a shared file of 304 test cases (`PizzaWizard.Tests/TestData/pricing-vectors.json`). The cases were priced by a third, independent implementation: `generate-pricing-vectors.mjs`, a short Node script written straight from the spec with exact integer arithmetic. It shares no code with `pricing.js`. You only need to run it after changing the pricing rules (`node PizzaWizard.Tests/TestData/generate-pricing-vectors.mjs`); the tests read the generated JSON. Both the C# test suite and the JavaScript test suite must reproduce every case exactly. The cases include awkward prices that land on half cents, to catch any rounding difference.

### Adding sizes, toppings, categories and promo codes

The menu is data: `Size` (base price), `ToppingCategory` (percent of base price) and `Topping` (which category it belongs to) are database rows. The pricer reads whatever rows are active, so a new size, topping or entire category such as "Gourmet, 15%" is a new row with no code change. One test does exactly this and checks the new items are priced correctly.

Promo codes are data too. A `PromoCode` row has:
- a **discount type**: percent off or amount off
- a **value**
- an optional **condition**: a minimum subtotal
- an optional **exclusivity group**: codes in the same group can't be used together

ILOVEPIZZA and SAVE5 share the group `order-discount`, which is how "cannot be combined" is modelled without writing either code's name into the logic. A new promo such as "$3 off orders over $15, can't be combined with ILOVEPIZZA" is one row. Tests show that a new promo with no group combines with ILOVEPIZZA, and a new one in the group conflicts.

**The limit, honestly:** this covers promo codes that fit the shapes already modelled. A new *kind* of promo, such as buy-one-get-one or only applying to certain toppings, still needs code. Today that means a new `PromoDiscountType` value and a case in the pricer's discount switch. My next step would be to move each discount type and condition into its own small class behind an `IPromoRule` interface, with the pricer only adding up the results. The data model wouldn't need to change.

### Order lifecycle

Status changes go through one transition table, `OrderStatusTransitions`. Customers may update or cancel only while an order is `NotStarted`. Every write to an order increments its `Version` column, which EF Core uses as a concurrency check. Each save only succeeds if `Version` still has the value it had when the order was read (`UPDATE ... WHERE Id = @id AND Version = @read`).

**A customer retries a submission after a timeout.**
1. The builder generates one idempotency key per order and keeps it in session storage, so it survives a page reload.
2. It sends the order with that key. Say the request reaches the server and the order is saved, but the response is lost and the phone times out.
3. The builder retries automatically, making up to 4 attempts in all, with increasing delays between them. If those also fail, the customer can press Place order again. Either way, the same key and the same order are sent.
4. The service finds an order with that key, checks a hash of the request body against the stored one, and returns the existing order (`200`) instead of creating a second one.
5. If two retries arrive at the same moment, the unique index on the key lets exactly one insert succeed. The other request then finds that order and returns it.
6. If the customer changed the order before pressing Place order again, the builder sends a new key, because it is a different order.

**Guarantee:** a key creates at most one order, and every retry with that key gets that same order back. The tests check this with 5 identical submits sent at once.

**A customer cancels at the moment the kitchen starts the order.**
1. Both requests read the order as `NotStarted` with, say, version 3.
2. Both try to save: one sets `Cancelled`, the other sets `Started`, and each asks for version 4.
3. SQLite handles the two updates one after another. The first one finds version 3 and succeeds.
4. The second finds version 4, so it updates no rows. EF Core throws a concurrency exception and that request gets `409 Conflict` with a message that the order changed.
5. If the requests don't actually overlap, the second one simply reads the new status, finds the move isn't allowed, and gets `409` too.

**Guarantee:** exactly one of the two wins, the order ends in the winner's status, and the loser is told. A test runs this race 10 times and checks for exactly one success each time. Customer updates use the same check, so the kitchen can't start an order halfway through an edit.

**Other retries are safe without keys:**
- An update replaces the whole order, so repeating it gives the same result. If the kitchen started the order between the first attempt and the retry, the retry is told it succeeded, as long as the order already contains exactly that change, rather than getting a misleading `409`.
- Cancelling an already-cancelled order returns `200`.
- Setting a status the order already has returns `200`.

### What I cut or faked, and what's next

**Cut or faked:**
- **No authentication**, per the brief. Anyone with an order ID can change that order, and the kitchen endpoints are open.
- **The kitchen is manual** (a console app), not a timer, so a reviewer can control timing when trying the cancel race.
- **Who wins a tie between the customer and the kitchen.** If a customer cancels or changes an order at the same moment the kitchen starts it, the version check makes it first come, first served: exactly one wins, and the tests show either side can win a cancel race. I would generally make the kitchen the source of truth for order status instead. It's far worse for the kitchen to start making a pizza and then find it was cancelled than for a customer to miss cancelling at the last second. Ties like this need two requests within milliseconds of each other, so I left it as a low priority.
- **An order that can never be submitted.** The browser and the server each calculate the price, and the 304 shared test cases keep them in step, but they can't cover every possible order. If some combination ever priced differently in the two places, that customer would be told "prices have changed" on every attempt and could never submit. The server already sends its correct total with the refusal, so given more time I'd have the page fall back to the server's total after one mismatch.
- **The order being built isn't saved.** If the page is refreshed or the browser crashes, the customer starts over. In a real environment I'd keep it in `localStorage` and add a "Start new order" button. The page already keeps the last placed order's ID in `localStorage`, so it wouldn't be a significant effort to expand that.
- **`EnsureCreated` instead of migrations.** In a real system I'd use migrations to keep a schema history, but it was unnecessary for a project of this size. The catch is that a schema change means deleting the database file.
- **OpenAPI descriptions.** The document at `/openapi/v1.json` only has what's generated automatically. Given slightly more time I'd have written proper descriptions for the endpoints and their responses.
- **Idempotency keys never expire,** and are stored as a column on the order rather than in a separate table.
- **No Docker Compose;** the run scripts cover the "one command" requirement.
- **The UI has no automated tests in the repo.**
- **The service runs over HTTP only.** There's no HTTPS profile or redirection; a real deployment would put TLS in front of it.
- **The pricing rules exist twice (C# and JavaScript).** The shared test cases keep them in step, but a change to the rules means editing both files. In a real deployment I would use a shared set of rules.
- **No rate limiting,** for example on promo code lookups.

**Next:**
1. The `IPromoRule` refactor described above. A new promo kind would then need a matching rule in `pricing.js` too, plus new shared test cases.
2. Expire idempotency keys after about 24 hours, and record the response status so a replay can return exactly what the first attempt returned.
3. Browser tests for the builder.
4. Put the Docker Compose file and migrations in place.
5. Basic authentication for the kitchen endpoints.

## Tests

Run with `dotnet test PizzaWizard.slnx`, and `node --test PizzaWizard.Web/tests/pricing.test.mjs` for the browser pricer.

**What I chose to test, and why:**
- **Pricing matches the spec (`OrderPricerTests`, `MoneyTests`).** Pricing correctness was the top priority. Covered:
  - every size, and every topping category on every size
  - two full orders worked out by hand ($34.98 with SAVE5 and a 15% tip; $32.16 with ILOVEPIZZA)
  - SAVE5 at exactly $20.00 and just over it
  - conflicting, unknown and lowercase promo codes
  - rounding halves up
  - discounts never below $0
  - both tip types and invalid tips
- **The browser and the server price identically (`SharedPricingVectorTests`, `pricing.test.mjs`).** Since the running total is now calculated in the browser, the most important new invariant is that it equals what the server charges. Both pricers are run against the same 304 shared cases, generated by an independent reference implementation. The cases include half-cent results such as 12.5% of $5.00, stacked promos, and tip percentages like 17.3%. The JS tests also check that validation messages and order descriptions match the server's word for word.
- **The totals always add up.** 1,000 randomly generated orders are priced and checked: each line total is unit price × quantity, the lines add up to the subtotal, the discount is between $0 and the subtotal, tax is 6.5% of the discounted subtotal, and total = subtotal − discount + tax + tip. The same order also always gets the same price. This finds rounding and ordering bugs that hand-picked examples miss.
- **Validation messages:** each invalid input produces the expected message, and all problems are reported at once.
- **Extensibility:** a new size, category, topping and promo code are priced without code changes.
- **The status transition table:** every pair of statuses is checked, not just the allowed moves.
- **The order service over HTTP (`OrderApiTests`), against a real SQLite file:**
  - the quoted total equals the charged total
  - a submit or update with a stale `expectedTotalCents` is refused with the correct quote, saves nothing, and doesn't use up the idempotency key
  - the price list has everything needed for pricing, and an unchanged price list returns `304`
  - promo code rules are returned one at a time, and unknown codes get `404`
  - the cents fields match the dollar fields and add up exactly
  - retried, simultaneous and reused-key submits
  - updates and cancels are refused once an order has started
  - cancelling twice is safe
  - the kitchen can't skip or reverse a status
  - when a cancel and a kitchen start race, exactly one wins
  - when a customer's change and a kitchen start race, each side's response matches what's stored, and no change lands on a started order
- **A price change while the service is running (`PriceChangeTests`).** The test changes the tax rate in the database. It then checks that the price list shows the new rate with a new `pricingVersion`, that a submit carrying the old total is refused with the correct new total ($35.47 at 8%), and that submitting the new total places the order. A second test covers a retried submit that arrives after a price change: the customer gets back the order already placed, at the price they agreed to, not a "price changed" error for an order that exists. This is the automated version of the manual check in the AI usage note.
- **Edge cases from the spec (`ApiEdgeCaseTests`):**
  - **Retried updates:** the same update sent twice gives the same result. A retried update whose first attempt was saved before the kitchen started the order is told it succeeded, rather than getting a misleading `409`. A genuinely new change to a started order is still refused.
  - **Malformed input:** invalid JSON, wrong types (`"quantity": "two"`), the removed `"None"` tip type and unknown kitchen statuses all get `400`, never a server error, and nothing is saved or changed.
  - **Promo rules on update:** an update that shrinks an order below $20 keeps SAVE5 but stops applying it, and an update with conflicting codes is refused with the stored order left untouched.
  - **Limits:** 50 line items is accepted and 51 is refused. Every endpoint returns `404` for an unknown order.
  - **Promo codes stay private:** the kitchen's order list and its status-change replies never contain promo codes, while the customer's own view of their order still does.
- **The worst-case race, forced every time (`ConcurrencyTests`).** In the races above, one request usually finishes before the other reads the order, so the status check settles it. Running them showed the `Version` check never actually fired. These tests use a test-only hook in EF Core (`SaveBarrier`) that holds each save until both requests have read the order, so both pass the status check and write against the same version. They check that:
  - the database rejects a save based on a stale version
  - for cancel vs. kitchen start, and for a customer change vs. kitchen start, exactly one request wins and the other gets `409` from the version check
  - the losing write leaves no trace, including the line items a failed change would have replaced

  These are the lifecycle guarantees the design write-up promises, so they are tested through the real HTTP API.

**Not covered:**
- **The web UI as a whole.** Its pricing module is tested (above), but the page itself has no automated browser tests in the repo. I tested it by hand, including a price change partway through an order (see the AI usage note), and it was also run in a headless browser against a stand-in API during development, but that harness isn't part of the repo.
- **Real network timeouts.** Retries are tested by repeating requests, not by dropping connections.

## AI usage note

I used Claude to draft the data model, the API endpoints, the pricing code, the tests, and the web UI, working step by step from the spec and reviewing each step before moving on. I reviewed every decision in the Assumptions section and can stand behind each one. Several were my calls that changed the AI's first version: pricing in the browser with a check at submit instead of asking the server on every change, sending cents through the API, moving tax into the database, dropping the separate "No tip" option, a console app for the kitchen, and keeping promo codes out of anything a customer can see. I also had it build the README through the working process before editing it myself.

**One AI output I had to fix:** the initial tests Claude built had a faulty assertion. The helper `TestMenu.Quote` built its failure message even when the order was valid, and building that message read `Errors`, which is null for a valid order. So 23 pricing tests crashed instead of checking anything. I fixed this before continuing, so the message is only built when the order is actually invalid.

**One thing I checked myself rather than trusting the AI:** that a price change between building an order and submitting it is caught, so a customer is never charged a total they weren't shown. With an order built in the browser, I changed the tax rate (at the time a `TaxPercent` setting in `appsettings.json`; it now lives in the `LocationTaxRates` table), restarted the order service without refreshing the page, and pressed Place order. The first time, the order went straight through at the new price with no warning, even though the automated tests passed. That led to two fixes: the web UI now sends `Cache-Control: no-cache`, so the browser can't keep running an old copy of the page's scripts, and a price change picked up in the background now blocks Place order until the customer acknowledges the new total. On the retry, the submit was refused and the page showed the new total for the customer to review before ordering.

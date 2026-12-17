# PizzaWizard

A pizza order builder and the order service it talks to, built for the *Pizza-Driven Development* take-home.

| Part | What it is | Where |
|---|---|---|
| **Order service** | ASP.NET Core minimal API, EF Core, SQLite | repo root (`PizzaWizard.csproj`) |
| **Order builder** | Static HTML/JS web UI served by its own small ASP.NET Core process | `PizzaWizard.Web/` |
| **Kitchen console** | Console app for the restaurant side: advances orders with a key press | `PizzaWizard.Kitchen/` |
| **Tests** | xUnit: pricing and status unit tests, plus HTTP tests against the real API | `PizzaWizard.Tests/` |

The builder, the kitchen console and the service are separate processes that talk only over HTTP. The builder does no pricing itself; every number it shows comes from the service.

## Running it

Requires the .NET 11 SDK. Nothing else: the SQLite database is created and seeded with the menu on first start.

**Start both (Windows):**
```
run
```
**Start both (macOS/Linux):**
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
```

The database file is `pizzawizard.db` in the repo root. Delete it to start fresh. The schema is created with `EnsureCreated` rather than migrations, so after a model change you must delete the file.

## Order service API

Every amount in a response is sent twice: in dollars with two decimal places for display (`total: 34.98`), and as whole cents for arithmetic (`totalCents: 3498`). Clients should only ever do math on the cents fields, because JavaScript numbers can't represent most decimal fractions exactly. Errors use RFC 7807 problem details; validation errors list a message per field, for example `"lineItems[0].quantity": ["Quantity must be between 1 and 100."]`. `PizzaWizard.http` has a runnable version of every request below.

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/menu` | Sizes, topping categories and toppings |
| POST | `/api/orders/quote` | Price a draft order without saving it (used for the running total) |
| POST | `/api/orders` | Submit an order. Requires an `Idempotency-Key` header |
| GET | `/api/orders/{id}` | The order, its status, description and charged totals |
| PUT | `/api/orders/{id}` | Replace the order's contents. Only while `NotStarted` |
| POST | `/api/orders/{id}/cancel` | Cancel. Only while `NotStarted` |
| GET | `/api/kitchen/orders?status=NotStarted` | Restaurant: list orders (status filter optional) |
| PUT | `/api/kitchen/orders/{id}/status` | Restaurant: move an order to its next status |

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

**Quote, update:** same body as submit. Quote needs no key and saves nothing. Update replaces the whole order and returns `409` once the kitchen has started it.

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

If the customer cancelled an order since the last refresh, pressing its key shows the service's `409` message instead of starting it. The same is available in a browser at **http://localhost:5200/kitchen.html**, or by calling the endpoint above directly, for example from `PizzaWizard.http`.

## Assumptions

Each place the requirements left open, and what I decided.

**Pricing**
1. **Money is whole cents.** Amounts are stored and added as integer cents. A percentage is the only thing that can produce a fraction of a cent, and each percentage result is rounded to the nearest cent, with halves rounded up (away from zero), as soon as it is calculated.
2. **Each topping is priced separately and rounded per topping**, as its category's percent of that pizza's base price. All current toppings come to whole cents anyway, so this only matters for future menu items.
3. **A topping can be added at most once per pizza.** There is no "double pepperoni"; asking for a topping twice is an error.
4. **"Tax is 6.5% of the total order" means the subtotal after discounts.** Tax is not charged on the tip.
5. **"Tip as a percentage of the total bill" means after discount and tax.** The tip itself is not taxed or discounted. There is no separate "no tip" option: the tip is always a dollar amount or a percentage, starting at $0.00 (or 0% if the customer switches to percent). A request with no tip is treated as a $0.00 tip.
6. **ILOVEPIZZA** takes 10% off the subtotal of the pizzas (before tax).
7. **SAVE5's "over $20" is strict and uses the subtotal before any discount and before tax.** Exactly $20.00 does not qualify.
8. **SAVE5 on an order of $20 or less is accepted but not applied**, and the quote says why. It is not an error, because the order may grow past $20 as the customer keeps building it, and it is checked again on every change, on submit and on update.
9. **Entering both SAVE5 and ILOVEPIZZA is an error**, rather than silently picking the better one. The customer is told to choose one.
10. **A discount can never take the order below $0.**
11. **Promo codes ignore case and surrounding spaces; entering the same code twice counts once.** An unknown code is an error.
12. **Limits:** 1 to 100 pizzas per line item, up to 50 line items, tip from $0 to $1,000 in whole cents, or 0% to 100%. Negative values are rejected.
13. **The tax rate and these limits are configuration** (the `Pricing` section of `appsettings.json`), not code.

**Orders and lifecycle**

14. **Cancelled is a fifth status.** The spec lists four, but a cancelled order needs a final state. Cancelling keeps the order record rather than deleting it.
15. **Status only moves forward, one step at a time:** Not Started → Started → Ready for Pickup → Delivered. The kitchen can't skip a step or go back.
16. **Updating an order replaces its entire contents** (PUT with the full order) and re-prices it with the current menu.
17. **Totals are fixed when the order is submitted or updated.** Reading an order returns those stored totals; it is never re-priced. If the menu changed between the customer's last quote and their submit, the price calculated at submit is the one charged, and the response shows it.
18. **The order ID is what lets someone see or change an order.** There are no customer accounts (per the brief), so anyone with the ID can see, change or cancel that order. IDs are random GUIDs, so they can't be guessed.
19. **The kitchen endpoints have no authentication**, per the brief.
20. **Description format:** one line per line item, like `2 x Large pizza with Bacon, Pepperoni`. Toppings are listed alphabetically, and a pizza without toppings says `with no toppings`.
21. **Idempotency keys never expire.** Fine for this exercise; see the cut list.

## Design write-up

### Money and where pricing lives

**Representation.** Money is held as integer cents (`long`) everywhere it is stored or added. Percentages are `decimal`. The only conversion back to whole cents is `Money.PercentOf`, which rounds to the nearest cent with halves rounded up. Converting to dollars happens only at the API boundary, and the API sends every amount in both forms: dollars for display and integer cents for arithmetic. The web UI reads only the cents fields and divides by 100 only to format them for display. So there is no floating-point arithmetic on money anywhere, in the service or the UI, and a future client that does add things up (for example, summing line items) gets exact results.

**Why integer cents rather than `decimal` in the database:** C#'s `decimal` is exact, but SQLite has no decimal type. EF Core stores `decimal` as TEXT there, so SQL can't compare, sort or sum amounts correctly. Integer cents are native to SQLite and exact. They also make "whole cents" impossible to break: a `long` can't hold a fraction of a cent, so every percentage has to go through the one rounding function before it can be stored. On a database with a real decimal type, `decimal(10,2)` would have been an equally reasonable choice.

**Calculation.** A single function, `OrderPricer.Calculate`, validates the order and prices it, in this order:
1. Each pizza: base price plus each topping's percentage, then multiplied by quantity.
2. Subtotal.
3. Discounts, each capped so the order can't go below $0.
4. Tax on the discounted subtotal.
5. Tip.
6. Total.

`Calculate` is a pure function of the order, the menu, the promo codes and the settings. It doesn't touch the database, so it can be tested on its own.

**It runs only in the order service.** The builder shows a running total by calling `POST /api/orders/quote` after every change, so the total the customer sees and the total they are charged come from the same code, as the spec requires ("must match"). Pricing in both places would mean two implementations that could drift apart, for example rounding differently. The cost is a network round trip per change. I limit that by waiting 250 ms after the last change before asking, and by ignoring any answer that arrives after a newer change. Submit and update re-price on the server and store that result, so even a tampered client can't change the price charged.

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
- An update replaces the whole order, so repeating it gives the same result.
- Cancelling an already-cancelled order returns `200`.
- Setting a status the order already has returns `200`.

### What I cut or faked, and what's next

**Cut or faked:**
- **No authentication**, per the brief. Anyone with an order ID can change that order, and the kitchen endpoints are open.
- **The kitchen is manual** (a console app and a web page), not a timer, so a reviewer can control timing when trying the cancel race.
- **`EnsureCreated` instead of migrations.** A schema change means deleting the database file.
- **Idempotency keys never expire,** and are stored as a column on the order rather than in a separate table.
- **No Docker Compose;** the run scripts cover the "one command" requirement.
- **The UI has no automated tests in the repo.**
- **The service runs over HTTP only;** the HTTPS profile isn't set up for the UI's cross-origin calls.

**Next:**
1. The `IPromoRule` refactor described above.
2. Expire idempotency keys after about 24 hours, and record the response status so a replay can return exactly what the first attempt returned.
3. Browser tests for the builder.
4. Put the Docker Compose file and migrations in place.
5. Basic authentication for the kitchen endpoints.

## Tests

Run with `dotnet test PizzaWizard.slnx`.

**What I chose to test, and why:**
- **Pricing matches the spec (`OrderPricerTests`, `MoneyTests`).** Pricing correctness was the top priority in the brief. Covered:
  - every size, and every topping category on every size
  - two full orders worked out by hand ($34.98 with SAVE5 and a 15% tip; $32.16 with ILOVEPIZZA)
  - SAVE5 at exactly $20.00 and just over it
  - conflicting, unknown and lowercase promo codes
  - rounding halves up
  - discounts never below $0
  - both tip types and invalid tips
- **The totals always add up.** 1,000 randomly generated orders are priced and checked: each line total is unit price × quantity, the lines add up to the subtotal, the discount is between $0 and the subtotal, tax is 6.5% of the discounted subtotal, and total = subtotal − discount + tax + tip. The same order also always gets the same price. This finds rounding and ordering bugs that hand-picked examples miss.
- **Validation messages:** each invalid input produces the expected message, and all problems are reported at once.
- **Extensibility:** a new size, category, topping and promo code are priced without code changes.
- **The status transition table:** every pair of statuses is checked, not just the allowed moves.
- **The order service over HTTP (`OrderApiTests`), against a real SQLite file:**
  - the quoted total equals the charged total
  - the cents fields match the dollar fields and add up exactly
  - retried, simultaneous and reused-key submits
  - updates and cancels are refused once an order has started
  - cancelling twice is safe
  - the kitchen can't skip or reverse a status
  - when a cancel and a kitchen start race, exactly one wins

  These are the lifecycle guarantees the design write-up promises, so they are tested through the real HTTP API.

**Not covered:**
- **The web UI.** I clicked through it by hand; there are no automated browser tests.
- **A customer update racing a kitchen start.** It uses the same version check as cancel-vs-start, which is tested, but this exact race isn't.
- **A menu change between a quote and a submit.**
- **Real network timeouts.** Retries are tested by repeating requests, not by dropping connections.

## AI usage note

> **TODO (Kyle): rewrite this in your own words before submitting. It must be accurate, and only you know some of it.**

I used Claude to draft the data model, the API endpoints, the pricing code, the tests, the web UI and this README, working step by step from the spec, and I reviewed each step before moving on.

**One AI output I had to fix:** in the first version of the tests, the helper `TestMenu.Quote` built its failure message before checking whether the order was valid. Building that message read `Errors`, which is null for a valid order, so 23 pricing tests crashed instead of checking anything. The test run's stack traces all pointed to that one line, and the fix was to build the message only when the order is actually invalid.

**One thing I checked myself rather than trusting the AI:** *TODO: describe one, for example checking the $34.98 worked example by hand against the pricing rules, or running the cancel-vs-start race in two browser tabs (customer page and kitchen page) and confirming only one succeeded.*

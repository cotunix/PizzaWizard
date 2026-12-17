// Checks the browser pricer against the shared pricing test cases, the same file the C# tests use.
// Run from the repo root:  node --test PizzaWizard.Web/tests/pricing.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { buildCatalog, priceOrder, percentOf } from "../wwwroot/js/pricing.js";

const vectors = JSON.parse(readFileSync(
  new URL("../../PizzaWizard.Tests/TestData/pricing-vectors.json", import.meta.url), "utf8"));
const catalog = buildCatalog(vectors.menu);
const promoRules = new Map(vectors.promos.map((p) => [p.code, p]));

test("matches every shared pricing case exactly", () => {
  for (const c of vectors.cases) {
    const result = priceOrder(c.request, catalog, promoRules);
    assert.ok(result.quote, `${c.name}: ${JSON.stringify(result.errors)}`);
    const { totals, lineItems } = result.quote;
    assert.deepEqual(
      {
        lines: lineItems.map((l) => ({ unitPriceCents: l.unitPriceCents, lineTotalCents: l.lineTotalCents })),
        subtotalCents: totals.subtotalCents,
        discountCents: totals.discountCents,
        taxCents: totals.taxCents,
        tipCents: totals.tipCents,
        totalCents: totals.totalCents,
      },
      c.expected,
      c.name);
  }
});

test("percentOf rounds halves away from zero with exact arithmetic", () => {
  assert.equal(percentOf(100, 6.5), 7);       // 6.5
  assert.equal(percentOf(300, 6.5), 20);      // 19.5
  assert.equal(percentOf(500, 12.5), 63);     // 62.5
  assert.equal(percentOf(1000, "12.3"), 123);
  assert.equal(percentOf(3356, 10), 336);     // 335.6
  // A case where floating point gets it wrong: 1.005 * 1000 = 1004.9999999999999 in a double.
  assert.equal(percentOf(1000, 100.5), 1005);
  assert.equal(percentOf(1, "0.5"), 0);       // 0.005 cents rounds to 0
  assert.equal(percentOf(100, "0.5"), 1);     // 0.5 cents rounds up
});

test("reports the same validation messages as the server", () => {
  const errors = priceOrder(
    {
      lineItems: [{ sizeId: "huge", quantity: 0, toppingIds: ["anchovies", "pepperoni", "pepperoni"] }],
      tip: { type: "Amount", value: "1.234" },
      promoCodes: ["SAVE5", "ILOVEPIZZA", "NOPE"],
    },
    catalog,
    promoRules).errors;

  assert.deepEqual(errors["lineItems[0].sizeId"], ["'huge' is not a size on the menu."]);
  assert.deepEqual(errors["lineItems[0].quantity"], ["Quantity must be between 1 and 100."]);
  assert.deepEqual(errors["lineItems[0].toppingIds"], ["'anchovies' is not a topping on the menu.", "Pepperoni is listed more than once."]);
  assert.deepEqual(errors["tip.value"], ["Tip amount must be in whole cents, e.g. 3.50."]);
  assert.deepEqual(errors.promoCodes, ["'NOPE' is not a valid promo code.", "SAVE5 and ILOVEPIZZA can't be used together. Choose one."]);
});

test("SAVE5 below the minimum is kept but not applied, with a message", () => {
  const { quote } = priceOrder(
    { lineItems: [{ sizeId: "small", quantity: 4, toppingIds: [] }], tip: { type: "Amount", value: 0 }, promoCodes: ["SAVE5"] },
    catalog,
    promoRules);
  assert.equal(quote.totals.discountCents, 0);
  assert.deepEqual(quote.promos, [{
    code: "SAVE5", applied: false, discountCents: 0,
    message: "SAVE5 needs an order over $20.00 before tax, so it wasn't applied.",
  }]);
});

test("describes the order the same way as the server", () => {
  const { quote } = priceOrder(
    {
      lineItems: [{ sizeId: "large", quantity: 2, toppingIds: ["pepperoni", "bacon"] }, { sizeId: "small", quantity: 1, toppingIds: [] }],
      tip: { type: "Percent", value: 15 },
      promoCodes: [],
    },
    catalog,
    promoRules);
  assert.equal(quote.description, "2 x Large pizza with Bacon, Pepperoni\n1 x Small pizza with no toppings");
});

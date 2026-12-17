// Generates pricing-vectors.json: shared test cases for the server (C#) and browser (JS) pricers.
//
// This is a third, independent implementation of the pricing rules, written straight from the
// spec. It deliberately does NOT import the app's pricing.js: both real pricers must produce
// exactly these numbers, so a rounding or ordering difference between them fails a test instead
// of reaching a customer.
//
// Exact arithmetic: every amount is a BigInt number of cents, and every percentage is turned
// into an exact fraction before it's applied. Results are rounded to the nearest cent, halves
// rounded up (all amounts here are positive).
//
// The menu adds a size and a topping category with awkward prices ($3.33, 12.5%) so that
// half-cent rounding is exercised; the real menu happens to price to whole cents.
//
// Run from the repo root (only needed after changing the pricing rules):
//   node PizzaWizard.Tests/TestData/generate-pricing-vectors.mjs

import { writeFileSync } from "node:fs";

const MENU = {
  sizes: [
    { id: "small", name: "Small", basePriceCents: 500 },
    { id: "medium", name: "Medium", basePriceCents: 700 },
    { id: "large", name: "Large", basePriceCents: 1200 },
    { id: "personal", name: "Personal", basePriceCents: 333 },
  ],
  toppingCategories: [
    {
      id: "basic", name: "Basic", pricePercentOfBase: 8, toppings: [
        { id: "pepperoni", name: "Pepperoni" }, { id: "sausage", name: "Sausage" },
        { id: "extra-cheese", name: "Extra cheese" }, { id: "onions", name: "Onions" },
        { id: "black-olives", name: "Black olives" }, { id: "green-peppers", name: "Green peppers" },
      ],
    },
    {
      id: "premium", name: "Premium", pricePercentOfBase: 11, toppings: [
        { id: "bacon", name: "Bacon" }, { id: "chicken", name: "Chicken" }, { id: "garlic", name: "Garlic" },
        { id: "artichoke-hearts", name: "Artichoke hearts" },
        { id: "sun-dried-tomatoes", name: "Sun-dried tomatoes" }, { id: "pineapple", name: "Pineapple" },
      ],
    },
    {
      id: "gourmet", name: "Gourmet", pricePercentOfBase: 12.5, toppings: [
        { id: "truffle", name: "Truffle" }, { id: "burrata", name: "Burrata" },
      ],
    },
  ],
  taxPercent: 6.5,
  limits: { maxLineItems: 50, maxQuantityPerLine: 100, maxTipAmountCents: 100000, maxTipPercent: 100 },
  pricingVersion: "test-vectors",
};

const PROMOS = [
  { code: "ILOVEPIZZA", description: "10% off", discountType: "PercentOff", discountPercent: 10,
    discountAmountCents: null, minimumSubtotalExclusiveCents: null, exclusivityGroup: "order-discount" },
  { code: "SAVE5", description: "$5 off over $20", discountType: "AmountOff", discountPercent: null,
    discountAmountCents: 500, minimumSubtotalExclusiveCents: 2000, exclusivityGroup: "order-discount" },
  { code: "QUARTER", description: "12.5% off", discountType: "PercentOff", discountPercent: 12.5,
    discountAmountCents: null, minimumSubtotalExclusiveCents: null, exclusivityGroup: null },
  { code: "TAKE2", description: "$2 off", discountType: "AmountOff", discountPercent: null,
    discountAmountCents: 200, minimumSubtotalExclusiveCents: null, exclusivityGroup: null },
];

// ---- exact decimal helpers ----

/** A decimal like 12.5 as an exact fraction { num, den } of BigInts. */
function fraction(value) {
  const [whole, decimals = ""] = String(value).split(".");
  return { num: BigInt(whole + decimals), den: 10n ** BigInt(decimals.length) };
}

/** percent% of cents, rounded to the nearest cent with halves rounded up (cents >= 0). */
function percentOf(cents, percent) {
  const p = fraction(percent);
  const num = BigInt(cents) * p.num;
  const den = 100n * p.den;
  return (2n * num + den) / (2n * den); // floor(num/den + 1/2)
}

/** A dollar amount with at most two decimals, as cents. */
function dollarsToCents(dollars) {
  const d = fraction(dollars);
  return (d.num * 100n) / d.den;
}

// ---- the pricing rules, from the spec ----

function price(request) {
  const sizes = new Map(MENU.sizes.map((s) => [s.id, BigInt(s.basePriceCents)]));
  const toppingPercent = new Map();
  for (const category of MENU.toppingCategories) {
    for (const t of category.toppings) toppingPercent.set(t.id, category.pricePercentOfBase);
  }
  const promos = new Map(PROMOS.map((p) => [p.code, p]));

  // Each pizza: base price plus each topping's percentage of the base, times quantity.
  const lines = request.lineItems.map((item) => {
    const base = sizes.get(item.sizeId);
    let unit = base;
    for (const t of item.toppingIds) unit += percentOf(base, toppingPercent.get(t));
    return { unit, total: unit * BigInt(item.quantity) };
  });
  const subtotal = lines.reduce((sum, l) => sum + l.total, 0n);

  // Promos in code order; a minimum must be strictly exceeded; never below $0.
  let discount = 0n;
  for (const code of [...request.promoCodes].sort()) {
    const p = promos.get(code);
    if (p.minimumSubtotalExclusiveCents !== null && subtotal <= BigInt(p.minimumSubtotalExclusiveCents)) continue;
    let amount = p.discountType === "PercentOff" ? percentOf(subtotal, p.discountPercent) : BigInt(p.discountAmountCents);
    if (amount > subtotal - discount) amount = subtotal - discount;
    discount += amount;
  }

  // Tax on the discounted subtotal; a percent tip is on the bill after tax.
  const taxable = subtotal - discount;
  const tax = percentOf(taxable, MENU.taxPercent);
  const tip = request.tip.type === "Amount"
    ? dollarsToCents(request.tip.value)
    : percentOf(taxable + tax, request.tip.value);

  return {
    lines: lines.map((l) => ({ unitPriceCents: Number(l.unit), lineTotalCents: Number(l.total) })),
    subtotalCents: Number(subtotal),
    discountCents: Number(discount),
    taxCents: Number(tax),
    tipCents: Number(tip),
    totalCents: Number(taxable + tax + tip),
  };
}

// ---- test cases ----

/** Small seeded random number generator (mulberry32), so the cases are the same every run. */
function seededRandom(seed) {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6d2b79f5) >>> 0;
    let t = state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

const random = seededRandom(20261217);
const randomInt = (min, max) => min + Math.floor(random() * (max - min + 1));
const pick = (list) => list[randomInt(0, list.length - 1)];
function sample(list, count) {
  const copy = [...list];
  const out = [];
  while (out.length < count) out.push(copy.splice(randomInt(0, copy.length - 1), 1)[0]);
  return out;
}

const sizeIds = MENU.sizes.map((s) => s.id);
const toppingIds = MENU.toppingCategories.flatMap((c) => c.toppings.map((t) => t.id));
const promoChoices = [[], ["ILOVEPIZZA"], ["SAVE5"], ["QUARTER"], ["TAKE2"],
  ["ILOVEPIZZA", "QUARTER"], ["SAVE5", "TAKE2"], ["QUARTER", "TAKE2"]];
const tipPercents = [0, 10, 12.5, 15, 17.3, 18, 20, 22.25, 33.3];

const cases = [
  // Hand-checked examples from the README and unit tests.
  {
    name: "worked example: SAVE5 and 15% tip",
    request: {
      lineItems: [{ sizeId: "large", quantity: 2, toppingIds: ["pepperoni", "bacon"] },
                  { sizeId: "small", quantity: 1, toppingIds: [] }],
      tip: { type: "Percent", value: 15 }, promoCodes: ["SAVE5"],
    },
  },
  {
    name: "SAVE5 at exactly $20 is not applied",
    request: { lineItems: [{ sizeId: "small", quantity: 4, toppingIds: [] }], tip: { type: "Amount", value: 0 }, promoCodes: ["SAVE5"] },
  },
  {
    name: "half-cent topping rounds up (12.5% of 500 = 62.5)",
    request: { lineItems: [{ sizeId: "small", quantity: 1, toppingIds: ["truffle"] }], tip: { type: "Amount", value: 0 }, promoCodes: [] },
  },
  {
    name: "stacked promos with half-cent rounding (12.5% of 333)",
    request: { lineItems: [{ sizeId: "personal", quantity: 1, toppingIds: [] }], tip: { type: "Amount", value: 1.25 }, promoCodes: ["TAKE2", "QUARTER"] },
  },
];

for (let n = 1; n <= 300; n++) {
  const lineItems = Array.from({ length: randomInt(1, 5) }, () => ({
    sizeId: pick(sizeIds),
    quantity: randomInt(1, 12),
    toppingIds: sample(toppingIds, randomInt(0, 5)),
  }));
  const tip = random() < 0.5
    ? { type: "Amount", value: randomInt(0, 2500) / 100 }
    : { type: "Percent", value: pick(tipPercents) };
  cases.push({ name: `random order ${n}`, request: { lineItems, tip, promoCodes: pick(promoChoices) } });
}

for (const c of cases) c.expected = price(c.request);

const output = {
  about: "Generated by generate-pricing-vectors.mjs. Both the C# and JS pricers must match these exactly.",
  menu: MENU,
  promos: PROMOS,
  cases,
};
const path = new URL("./pricing-vectors.json", import.meta.url);
writeFileSync(path, JSON.stringify(output, null, 1) + "\n", "utf8");
console.log(`Wrote ${cases.length} cases to ${path.pathname}`);

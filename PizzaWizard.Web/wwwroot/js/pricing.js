// Prices an order in the browser from the price list loaded from GET /api/menu.
//
// This is a line-by-line mirror of Pricing/OrderPricer.cs on the server: same steps, same
// rounding, same validation messages. The server still prices every order again at submit and
// refuses (409 "price-changed") if its total differs, so this copy can never cause a wrong
// charge, only a wrong preview. Both copies are checked against the same test cases in
// PizzaWizard.Tests/TestData/pricing-vectors.json (see tests/pricing.test.mjs).
//
// Money is integer cents throughout. Percentages are applied with exact integer (BigInt)
// arithmetic and rounded to the nearest cent, halves away from zero, like the server's decimal
// Math.Round(..., MidpointRounding.AwayFromZero). No floating-point math touches money.
//
// This module has no browser dependencies, so Node can run its tests.

const currency = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });

/** Display-only: integer cents to "$12.34". */
export const formatCents = (cents) => currency.format(cents / 100);

/** A decimal number (number or string) as an exact fraction: [numerator BigInt, decimal places]. */
function toScaled(value) {
  let text = typeof value === "number" ? String(value) : String(value ?? "").trim();
  if (/e/i.test(text)) text = Number(text).toFixed(20).replace(/\.?0+$/, "");
  const match = /^(-?)(\d*)(?:\.(\d*))?$/.exec(text);
  if (!match || (match[2] === "" && !match[3])) throw new Error(`Not a decimal number: ${value}`);
  const fraction = match[3] ?? "";
  const digits = BigInt((match[2] || "0") + fraction);
  return [match[1] === "-" ? -digits : digits, fraction.length];
}

function roundHalfAwayFromZero(numerator, denominator) {
  let quotient = numerator / denominator; // BigInt division truncates toward zero
  const remainder = numerator % denominator;
  const absRemainder = remainder < 0n ? -remainder : remainder;
  if (2n * absRemainder >= denominator) quotient += numerator < 0n ? -1n : 1n;
  return quotient;
}

/** Mirrors Money.PercentOf: percent% of cents, rounded to whole cents, halves away from zero. */
export function percentOf(cents, percent) {
  const [percentDigits, places] = toScaled(percent);
  const numerator = BigInt(cents) * percentDigits;
  const denominator = 100n * 10n ** BigInt(places);
  return Number(roundHalfAwayFromZero(numerator, denominator));
}

/** Mirrors Money.RoundToCents(dollars * 100). */
function dollarsToCents(dollars) {
  const [digits, places] = toScaled(dollars);
  return places <= 2
    ? Number(digits * 10n ** BigInt(2 - places))
    : Number(roundHalfAwayFromZero(digits, 10n ** BigInt(places - 2)));
}

/** True if a dollar amount has no fraction of a cent (3.50 and 3.500 are fine, 3.505 isn't). */
function isWholeCents(dollars) {
  const [digits, places] = toScaled(dollars);
  return places <= 2 || digits % 10n ** BigInt(places - 2) === 0n;
}

function compareDecimal(a, b) {
  const [ad, ap] = toScaled(a);
  const [bd, bp] = toScaled(b);
  const scale = Math.max(ap, bp);
  const left = ad * 10n ** BigInt(scale - ap);
  const right = bd * 10n ** BigInt(scale - bp);
  return left < right ? -1 : left > right ? 1 : 0;
}

/** Same comparison as the server's StringComparer.Ordinal, for identical ordering. */
const ordinal = (a, b) => (a < b ? -1 : a > b ? 1 : 0);

export function describeLine(quantity, sizeName, toppingNames) {
  const toppings = toppingNames.length === 0 ? "no toppings" : toppingNames.join(", ");
  return `${quantity} x ${sizeName} pizza with ${toppings}`;
}

/**
 * Index the price list from GET /api/menu for pricing.
 * @param {object} menu  { sizes, toppingCategories, taxPercent, limits, pricingVersion }
 */
export function buildCatalog(menu) {
  const sizes = new Map(menu.sizes.map((s) => [s.id, s]));
  const toppings = new Map();
  for (const category of menu.toppingCategories) {
    for (const topping of category.toppings) {
      toppings.set(topping.id, { ...topping, pricePercentOfBase: category.pricePercentOfBase });
    }
  }
  return { sizes, toppings, taxPercent: menu.taxPercent, limits: menu.limits, version: menu.pricingVersion };
}

/**
 * Mirrors OrderPricer.Calculate.
 * @param request  { lineItems: [{ sizeId, quantity, toppingIds }], tip: { type, value }, promoCodes }
 * @param catalog  from buildCatalog
 * @param promoRules  Map of upper-case code -> rule from GET /api/promo-codes/{code}
 * @returns { quote } or { errors: { "lineItems[0].quantity": ["..."] } }
 */
export function priceOrder(request, catalog, promoRules) {
  const errors = {};
  const error = (key, message) => (errors[key] ??= []).push(message);
  const { limits } = catalog;

  // ---- Line items ----
  const requestLines = request.lineItems ?? [];
  if (requestLines.length === 0) error("lineItems", "Add at least one pizza to the order.");
  if (requestLines.length > limits.maxLineItems) error("lineItems", `An order can have at most ${limits.maxLineItems} line items.`);

  const lines = [];
  requestLines.forEach((item, i) => {
    const key = `lineItems[${i}]`;
    if (item == null) {
      error(key, "Line item is missing.");
      return;
    }

    let lineOk = true;
    const size = catalog.sizes.get(String(item.sizeId ?? "").trim().toLowerCase());
    if (!size) {
      error(`${key}.sizeId`, `'${item.sizeId}' is not a size on the menu.`);
      lineOk = false;
    }

    const quantity = item.quantity;
    if (!Number.isInteger(quantity) || quantity < 1 || quantity > limits.maxQuantityPerLine) {
      error(`${key}.quantity`, `Quantity must be between 1 and ${limits.maxQuantityPerLine}.`);
      lineOk = false;
    }

    const lineToppings = [];
    const seen = new Set();
    for (const rawId of item.toppingIds ?? []) {
      const id = String(rawId ?? "").trim().toLowerCase();
      const topping = catalog.toppings.get(id);
      if (!topping) {
        error(`${key}.toppingIds`, `'${rawId}' is not a topping on the menu.`);
        lineOk = false;
        continue;
      }
      if (seen.has(id)) {
        error(`${key}.toppingIds`, `${topping.name} is listed more than once.`);
        lineOk = false;
        continue;
      }
      seen.add(id);
      lineToppings.push(topping);
    }

    if (!lineOk || !size) return;

    const baseCents = size.basePriceCents;
    const unitPriceCents = baseCents + lineToppings.reduce((sum, t) => sum + percentOf(baseCents, t.pricePercentOfBase), 0);
    const toppings = [...lineToppings].sort((a, b) => ordinal(a.name, b.name)).map((t) => ({ id: t.id, name: t.name }));
    lines.push({
      position: i,
      sizeId: size.id,
      sizeName: size.name,
      quantity,
      toppings,
      unitPriceCents,
      lineTotalCents: unitPriceCents * quantity,
      description: describeLine(quantity, size.name, toppings.map((t) => t.name)),
    });
  });

  // ---- Promo codes ----
  const enteredPromos = [];
  const seenCodes = new Set();
  for (const raw of request.promoCodes ?? []) {
    const code = String(raw ?? "").trim().toUpperCase();
    if (code.length === 0 || seenCodes.has(code)) continue; // blank or repeated entries are ignored
    seenCodes.add(code);
    const promo = promoRules.get(code);
    if (!promo) {
      error("promoCodes", `'${String(raw).trim()}' is not a valid promo code.`);
      continue;
    }
    enteredPromos.push(promo);
  }

  const groups = new Map();
  for (const promo of enteredPromos) {
    if (promo.exclusivityGroup == null) continue;
    if (!groups.has(promo.exclusivityGroup)) groups.set(promo.exclusivityGroup, []);
    groups.get(promo.exclusivityGroup).push(promo);
  }
  for (const group of groups.values()) {
    if (group.length > 1) error("promoCodes", `${group.map((p) => p.code).join(" and ")} can't be used together. Choose one.`);
  }

  // ---- Tip ----
  // No tip given means a $0.00 dollar tip.
  const tip = request.tip ?? { type: "Amount", value: 0 };
  let tipValueOk = true;
  try { toScaled(tip.value); } catch { tipValueOk = false; }
  if (tip.type === "Amount") {
    if (!tipValueOk) error("tip.value", "Enter the tip as a number, like 3.50.");
    else if (compareDecimal(tip.value, 0) < 0) error("tip.value", "Tip can't be negative.");
    else if (!isWholeCents(tip.value)) error("tip.value", "Tip amount must be in whole cents, e.g. 3.50.");
    else if (dollarsToCents(tip.value) > limits.maxTipAmountCents) error("tip.value", `Tip can't be more than ${formatCents(limits.maxTipAmountCents)}.`);
  } else if (tip.type === "Percent") {
    if (!tipValueOk || compareDecimal(tip.value, 0) < 0 || compareDecimal(tip.value, limits.maxTipPercent) > 0) {
      error("tip.value", `Tip percentage must be between 0 and ${limits.maxTipPercent}.`);
    }
  } else {
    error("tip.type", "Tip type must be Amount or Percent.");
  }

  if (Object.keys(errors).length > 0) return { errors };

  // ---- Totals ----
  const subtotalCents = lines.reduce((sum, l) => sum + l.lineTotalCents, 0);

  let discountCents = 0;
  const promos = [];
  for (const promo of [...enteredPromos].sort((a, b) => ordinal(a.code, b.code))) {
    const min = promo.minimumSubtotalExclusiveCents;
    if (min != null && subtotalCents <= min) {
      promos.push({
        code: promo.code,
        applied: false,
        discountCents: 0,
        message: `${promo.code} needs an order over ${formatCents(min)} before tax, so it wasn't applied.`,
      });
      continue;
    }

    let amount =
      promo.discountType === "PercentOff" ? percentOf(subtotalCents, promo.discountPercent ?? 0)
      : promo.discountType === "AmountOff" ? promo.discountAmountCents ?? 0
      : 0;
    amount = Math.min(amount, subtotalCents - discountCents); // never discount below $0
    discountCents += amount;
    promos.push({ code: promo.code, applied: true, discountCents: amount, message: null });
  }

  const taxable = subtotalCents - discountCents;
  const taxCents = percentOf(taxable, catalog.taxPercent);
  const tipCents = tip.type === "Amount" ? dollarsToCents(tip.value) : percentOf(taxable + taxCents, tip.value);

  return {
    quote: {
      lineItems: lines,
      promos,
      tip: { type: tip.type, value: tip.value },
      totals: {
        subtotalCents,
        discountCents,
        taxCents,
        tipCents,
        totalCents: taxable + taxCents + tipCents,
      },
      description: lines.map((l) => l.description).join("\n"),
    },
  };
}

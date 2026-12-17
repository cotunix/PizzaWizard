"""Generates pricing-vectors.json: shared test cases for the server (C#) and browser (JS) pricers.

This is a third, independent implementation of the pricing rules, written straight from the spec
with Python's exact Decimal type. Both real pricers must produce exactly these numbers, so a
rounding or ordering difference between them fails a test instead of reaching a customer.

The menu here deliberately adds a size and a topping category with awkward prices (333 cents,
12.5%) so that half-cent rounding is exercised; the real menu happens to price to whole cents.

Run:  python generate_pricing_vectors.py   (rewrites pricing-vectors.json next to this file)
"""
import json
import random
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path

MENU = {
    "sizes": [
        {"id": "small", "name": "Small", "basePriceCents": 500},
        {"id": "medium", "name": "Medium", "basePriceCents": 700},
        {"id": "large", "name": "Large", "basePriceCents": 1200},
        {"id": "personal", "name": "Personal", "basePriceCents": 333},
    ],
    "toppingCategories": [
        {"id": "basic", "name": "Basic", "pricePercentOfBase": 8, "toppings": [
            {"id": "pepperoni", "name": "Pepperoni"}, {"id": "sausage", "name": "Sausage"},
            {"id": "extra-cheese", "name": "Extra cheese"}, {"id": "onions", "name": "Onions"},
            {"id": "black-olives", "name": "Black olives"}, {"id": "green-peppers", "name": "Green peppers"}]},
        {"id": "premium", "name": "Premium", "pricePercentOfBase": 11, "toppings": [
            {"id": "bacon", "name": "Bacon"}, {"id": "chicken", "name": "Chicken"}, {"id": "garlic", "name": "Garlic"},
            {"id": "artichoke-hearts", "name": "Artichoke hearts"},
            {"id": "sun-dried-tomatoes", "name": "Sun-dried tomatoes"}, {"id": "pineapple", "name": "Pineapple"}]},
        {"id": "gourmet", "name": "Gourmet", "pricePercentOfBase": 12.5, "toppings": [
            {"id": "truffle", "name": "Truffle"}, {"id": "burrata", "name": "Burrata"}]},
    ],
    "taxPercent": 6.5,
    "limits": {"maxLineItems": 50, "maxQuantityPerLine": 100, "maxTipAmountCents": 100000, "maxTipPercent": 100},
    "pricingVersion": "test-vectors",
}

PROMOS = [
    {"code": "ILOVEPIZZA", "description": "10% off", "discountType": "PercentOff", "discountPercent": 10,
     "discountAmountCents": None, "minimumSubtotalExclusiveCents": None, "exclusivityGroup": "order-discount"},
    {"code": "SAVE5", "description": "$5 off over $20", "discountType": "AmountOff", "discountPercent": None,
     "discountAmountCents": 500, "minimumSubtotalExclusiveCents": 2000, "exclusivityGroup": "order-discount"},
    {"code": "QUARTER", "description": "12.5% off", "discountType": "PercentOff", "discountPercent": 12.5,
     "discountAmountCents": None, "minimumSubtotalExclusiveCents": None, "exclusivityGroup": None},
    {"code": "TAKE2", "description": "$2 off", "discountType": "AmountOff", "discountPercent": None,
     "discountAmountCents": 200, "minimumSubtotalExclusiveCents": None, "exclusivityGroup": None},
]


def pct(cents, percent):
    """percent% of cents, rounded to whole cents, halves away from zero (all values here are >= 0)."""
    return int((Decimal(cents) * Decimal(str(percent)) / 100).quantize(Decimal(1), rounding=ROUND_HALF_UP))


def price(request):
    sizes = {s["id"]: s for s in MENU["sizes"]}
    toppings = {t["id"]: c["pricePercentOfBase"] for c in MENU["toppingCategories"] for t in c["toppings"]}
    promos = {p["code"]: p for p in PROMOS}

    lines = []
    for item in request["lineItems"]:
        base = sizes[item["sizeId"]]["basePriceCents"]
        unit = base + sum(pct(base, toppings[t]) for t in item["toppingIds"])
        lines.append({"unitPriceCents": unit, "lineTotalCents": unit * item["quantity"]})
    subtotal = sum(l["lineTotalCents"] for l in lines)

    discount = 0
    for code in sorted(request["promoCodes"]):
        p = promos[code]
        if p["minimumSubtotalExclusiveCents"] is not None and subtotal <= p["minimumSubtotalExclusiveCents"]:
            continue
        amount = pct(subtotal, p["discountPercent"]) if p["discountType"] == "PercentOff" else p["discountAmountCents"]
        amount = min(amount, subtotal - discount)
        discount += amount

    taxable = subtotal - discount
    tax = pct(taxable, MENU["taxPercent"])
    tip = request["tip"]
    if tip["type"] == "Amount":
        tip_cents = int(Decimal(str(tip["value"])) * 100)
    else:
        tip_cents = pct(taxable + tax, tip["value"])
    return {
        "lines": lines,
        "subtotalCents": subtotal,
        "discountCents": discount,
        "taxCents": tax,
        "tipCents": tip_cents,
        "totalCents": taxable + tax + tip_cents,
    }


def main():
    rng = random.Random(20261217)
    size_ids = [s["id"] for s in MENU["sizes"]]
    topping_ids = [t["id"] for c in MENU["toppingCategories"] for t in c["toppings"]]
    promo_choices = [[], ["ILOVEPIZZA"], ["SAVE5"], ["QUARTER"], ["TAKE2"],
                     ["ILOVEPIZZA", "QUARTER"], ["SAVE5", "TAKE2"], ["QUARTER", "TAKE2"]]
    tip_percents = [0, 10, 12.5, 15, 17.3, 18, 20, 22.25, 33.3]

    cases = [
        # Hand-checked examples from the README and unit tests.
        {"name": "worked example: SAVE5 and 15% tip",
         "request": {"lineItems": [{"sizeId": "large", "quantity": 2, "toppingIds": ["pepperoni", "bacon"]},
                                   {"sizeId": "small", "quantity": 1, "toppingIds": []}],
                     "tip": {"type": "Percent", "value": 15}, "promoCodes": ["SAVE5"]}},
        {"name": "SAVE5 at exactly $20 is not applied",
         "request": {"lineItems": [{"sizeId": "small", "quantity": 4, "toppingIds": []}],
                     "tip": {"type": "Amount", "value": 0}, "promoCodes": ["SAVE5"]}},
        {"name": "half-cent topping rounds up (12.5% of 500 = 62.5)",
         "request": {"lineItems": [{"sizeId": "small", "quantity": 1, "toppingIds": ["truffle"]}],
                     "tip": {"type": "Amount", "value": 0}, "promoCodes": []}},
        {"name": "stacked promos with half-cent rounding (12.5% of 333)",
         "request": {"lineItems": [{"sizeId": "personal", "quantity": 1, "toppingIds": []}],
                     "tip": {"type": "Amount", "value": 1.25}, "promoCodes": ["TAKE2", "QUARTER"]}},
    ]

    for n in range(300):
        line_items = []
        for _ in range(rng.randint(1, 5)):
            line_items.append({
                "sizeId": rng.choice(size_ids),
                "quantity": rng.randint(1, 12),
                "toppingIds": rng.sample(topping_ids, rng.randint(0, 5)),
            })
        if rng.random() < 0.5:
            tip = {"type": "Amount", "value": rng.randint(0, 2500) / 100}
        else:
            tip = {"type": "Percent", "value": rng.choice(tip_percents)}
        cases.append({"name": f"random order {n + 1}",
                      "request": {"lineItems": line_items, "tip": tip, "promoCodes": rng.choice(promo_choices)}})

    for case in cases:
        case["expected"] = price(case["request"])

    out = {
        "about": "Generated by generate_pricing_vectors.py. Both the C# and JS pricers must match these exactly.",
        "menu": MENU,
        "promos": PROMOS,
        "cases": cases,
    }
    path = Path(__file__).with_name("pricing-vectors.json")
    path.write_text(json.dumps(out, indent=1) + "\n", encoding="utf-8")
    print(f"Wrote {len(cases)} cases to {path}")


if __name__ == "__main__":
    main()

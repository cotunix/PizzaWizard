import * as api from "./api.js";
import { buildCatalog, priceOrder } from "./pricing.js";

// Prices are loaded once (GET /api/menu) and the order is priced here in the browser as the
// customer edits it: no network calls per change. The server prices the order again at submit
// and refuses if its total differs from the one shown (409 "price-changed"); the page then
// reloads prices, re-prices everything and tells the customer the new total.

const { formatCents, escapeHtml, STATUS_LABELS } = api;
const $ = (selector) => document.querySelector(selector);

const POLL_MS = 5000;
const PRICE_CHECK_AFTER_MS = 5 * 60 * 1000; // re-check prices when the tab comes back after this long
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const TERMINAL = new Set(["Delivered", "Cancelled"]);
const TIP_DEFAULTS = { Amount: "0.00", Percent: "0" };

const state = {
  menu: null,             // the price list from GET /api/menu
  catalog: null,          // the price list indexed for pricing.js
  promoRules: new Map(),  // code -> rule, looked up when the customer applies a code
  pricesCheckedAt: 0,
  priceReviewNeeded: false, // prices changed in the background; the customer must acknowledge before ordering
  lines: [],              // { key, sizeId, quantity (as typed), toppingIds: Set }
  tipType: "Amount",
  tipValues: { ...TIP_DEFAULTS }, // what the customer typed for each mode, so switching back keeps it
  promoCodes: [],
  quote: null,            // the order priced locally from the price list
  errors: null,           // validation errors keyed like the service's: "lineItems[0].quantity"
  showDescription: false,
  busy: false,
  editingOrderId: null,
  currentOrder: null,
};

let nextLineKey = 1;
let pollTimer = null;

const storage = {
  get(key) { try { return window.localStorage.getItem(key); } catch { return null; } },
  set(key, value) { try { window.localStorage.setItem(key, value); } catch { /* ignore */ } },
  remove(key) { try { window.localStorage.removeItem(key); } catch { /* ignore */ } },
  getSession(key) { try { return JSON.parse(window.sessionStorage.getItem(key)); } catch { return null; } },
  setSession(key, value) { try { window.sessionStorage.setItem(key, JSON.stringify(value)); } catch { /* ignore */ } },
  removeSession(key) { try { window.sessionStorage.removeItem(key); } catch { /* ignore */ } },
};

const LAST_ORDER_KEY = "pizzawizard.lastOrderId";
const PENDING_SUBMIT_KEY = "pizzawizard.pendingSubmit";

init();

// ---------------------------------------------------------------- startup

async function init() {
  wireEvents();
  try {
    const { data } = await api.withRetry(() => api.getMenu());
    applyMenu(data);
  } catch (err) {
    $("#menu-error").textContent = `Couldn't load the menu. ${err.message} Reload the page to try again.`;
    return;
  }
  resetBuilder();

  const lastOrderId = storage.get(LAST_ORDER_KEY);
  if (lastOrderId) loadOrder(lastOrderId, { quiet: true });
}

function wireEvents() {
  $("#lines").addEventListener("input", onLineInput);
  $("#lines").addEventListener("click", (e) => {
    const button = e.target.closest("[data-action='remove-line']");
    if (!button) return;
    const key = Number(button.closest(".line").dataset.key);
    state.lines = state.lines.filter((l) => l.key !== key);
    renderLines();
    orderChanged();
  });

  $("#add-line").addEventListener("click", () => {
    state.lines.push(newLine());
    renderLines();
    orderChanged();
    document.querySelector(".line:last-of-type select")?.focus();
  });

  document.querySelectorAll("input[name='tip-type']").forEach((radio) =>
    radio.addEventListener("change", () => {
      state.tipType = radio.value;
      renderTip();
      orderChanged();
      $("#tip-value").focus();
    }));
  $("#tip-value").addEventListener("input", (e) => {
    state.tipValues[state.tipType] = e.target.value;
    orderChanged();
  });

  $("#promo-form").addEventListener("submit", (e) => {
    e.preventDefault();
    addPromo($("#promo-input").value);
  });
  $("#promo-chips").addEventListener("click", (e) => {
    const button = e.target.closest("[data-remove-promo]");
    if (!button) return;
    state.promoCodes = state.promoCodes.filter((c) => c !== button.dataset.removePromo);
    $("#promo-message").textContent = "";
    renderPromos();
    orderChanged();
  });

  // Coming back to a tab that's been open a while: check for new prices (a 304 if unchanged).
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible" && state.menu && Date.now() - state.pricesCheckedAt > PRICE_CHECK_AFTER_MS) {
      reloadPrices().then(({ before, after, dropped, removedItems }) => {
        const totalChanged = before !== null && after !== null && before !== after;
        if (!totalChanged && !dropped.length && !removedItems) return;

        // Don't let the new total slip by: ordering is blocked until the customer says they've seen it.
        const notes = [];
        if (totalChanged) notes.push(`Prices were updated while you were away. Your total is now ${formatCents(after)} (it was ${formatCents(before)}).`);
        if (dropped.length) notes.push(`${dropped.join(", ")} is no longer available and was removed.`);
        if (removedItems) notes.push("Some items are no longer on the menu and were removed.");
        state.priceReviewNeeded = true;
        setPriceNotice(notes.join(" "), { requireAcknowledgement: true });
        renderSummary();
      }).catch(() => { /* keep the current prices; the server still checks at submit */ });
    }
  });

  $("#price-notice").addEventListener("click", (e) => {
    if (!e.target.closest("[data-action='ack-prices']")) return;
    state.priceReviewNeeded = false;
    setPriceNotice("");
    renderSummary();
    $("#submit-btn").focus();
  });

  $("#describe-btn").addEventListener("click", () => {
    state.showDescription = !state.showDescription;
    renderSummary();
  });

  $("#submit-btn").addEventListener("click", submit);
  $("#discard-btn").addEventListener("click", () => {
    resetBuilder();
    setSubmitStatus("");
  });

  $("#lookup-form").addEventListener("submit", (e) => {
    e.preventDefault();
    const id = $("#lookup-input").value.trim();
    $("#lookup-message").textContent = "";
    if (!GUID.test(id)) {
      $("#lookup-message").textContent = "That doesn't look like an order ID. It should look like 3f2a9c1e-…";
      return;
    }
    loadOrder(id);
  });

  $("#order-view").addEventListener("click", onOrderViewClick);
}

// ---------------------------------------------------------------- builder state

function newLine(sizeId = state.menu.sizes[0]?.id ?? "", quantity = "1", toppingIds = []) {
  return { key: nextLineKey++, sizeId, quantity: String(quantity), toppingIds: new Set(toppingIds) };
}

function resetBuilder() {
  state.lines = [newLine()];
  state.tipType = "Amount";
  state.tipValues = { ...TIP_DEFAULTS };
  state.promoCodes = [];
  state.editingOrderId = null;
  state.priceReviewNeeded = false;
  $("#promo-input").value = "";
  $("#promo-message").textContent = "";
  recompute();
  renderAll();
}

async function loadIntoBuilder(order) {
  // The order's promo codes need their rules for local pricing.
  const codes = order.promos.map((p) => p.code);
  const dropped = await loadPromoRules(codes);

  state.lines = order.lineItems.map((l) => newLine(l.sizeId, l.quantity, l.toppings.map((t) => t.id)));
  state.tipType = order.tip.type;
  state.tipValues = { ...TIP_DEFAULTS };
  state.tipValues[order.tip.type] = order.tip.type === "Amount"
    ? Number(order.tip.value).toFixed(2)
    : String(order.tip.value);
  state.promoCodes = codes.filter((c) => !dropped.includes(c));
  state.editingOrderId = order.id;
  $("#promo-message").textContent = dropped.length ? `${dropped.join(", ")} is no longer available and was removed.` : "";
  sanitizeLines();
  recompute();
  renderAll();
  $(".builder").scrollIntoView({ behavior: "smooth" });
}

/** The order as typed. The tip stays a string here so local pricing is exact. */
function buildRequest() {
  return {
    lineItems: state.lines.map((l) => ({
      sizeId: l.sizeId,
      quantity: Number(l.quantity),
      toppingIds: [...l.toppingIds],
    })),
    tip: { type: state.tipType, value: currentTipValue().trim() },
    promoCodes: [...state.promoCodes],
  };
}

/** What's sent to the service: the order plus the total the customer was shown. */
function buildServerRequest() {
  const request = buildRequest();
  return {
    ...request,
    tip: { ...request.tip, value: Number(request.tip.value) },
    expectedTotalCents: state.quote.totals.totalCents,
  };
}

/** Catches input that isn't a number at all. Everything else is checked by pricing.js (and the server). */
function validateLocally() {
  const errors = {};
  const add = (key, message) => (errors[key] ??= []).push(message);

  state.lines.forEach((line, i) => {
    if (!/^\d+$/.test(line.quantity.trim())) add(`lineItems[${i}].quantity`, "Quantity must be a whole number from 1 to 100.");
  });

  const tip = currentTipValue().trim();
  if (tip === "") {
    add("tip.value", state.tipType === "Amount"
      ? "Enter a tip amount, like 3.50. Enter 0.00 for no tip."
      : "Enter a tip percentage, like 15. Enter 0 for no tip.");
  } else if (!/^\d+(\.\d+)?$/.test(tip)) {
    add("tip.value", "The tip must be a number, like 3.50 or 15.");
  }
  return Object.keys(errors).length ? errors : null;
}

function currentTipValue() {
  return state.tipValues[state.tipType] ?? "";
}

function onLineInput(e) {
  const card = e.target.closest(".line");
  if (!card) return;
  const line = state.lines.find((l) => l.key === Number(card.dataset.key));
  if (!line) return;

  if (e.target.dataset.field === "size") line.sizeId = e.target.value;
  else if (e.target.dataset.field === "quantity") line.quantity = e.target.value;
  else if (e.target.dataset.topping) {
    if (e.target.checked) line.toppingIds.add(e.target.dataset.topping);
    else line.toppingIds.delete(e.target.dataset.topping);
  } else return;

  orderChanged();
}

// ---------------------------------------------------------------- prices and running total

function applyMenu(menu) {
  state.menu = menu;
  state.catalog = buildCatalog(menu);
  state.pricesCheckedAt = Date.now();
}

/** Re-prices the order locally. Runs on every change; no network. */
function recompute() {
  if (!state.catalog) return;
  const localErrors = validateLocally();
  if (localErrors) {
    state.quote = null;
    state.errors = localErrors;
    return;
  }
  const result = priceOrder(buildRequest(), state.catalog, state.promoRules);
  state.quote = result.quote ?? null;
  state.errors = result.errors ?? null;
}

function orderChanged() {
  recompute();
  renderSummary();
}

/**
 * Loads the current price list and the rules for the applied promo codes, then re-prices and
 * redraws everything (size labels, topping percentages, line prices, totals).
 * Returns the total before and after so the caller can tell the customer what changed.
 */
async function reloadPrices() {
  const before = state.quote?.totals.totalCents ?? null;
  const { data } = await api.getMenu({ revalidate: true });
  applyMenu(data);

  state.promoRules = new Map();
  const dropped = await loadPromoRules(state.promoCodes);
  state.promoCodes = state.promoCodes.filter((c) => !dropped.includes(c));
  const removedItems = sanitizeLines();

  recompute();
  renderAll();
  return { before, after: state.quote?.totals.totalCents ?? null, dropped, removedItems };
}

/** Fetches rules for codes not already loaded. Returns the codes that no longer exist. */
async function loadPromoRules(codes) {
  const dropped = [];
  for (const code of codes) {
    if (state.promoRules.has(code)) continue;
    try {
      const { data } = await api.getPromoCode(code);
      state.promoRules.set(code, data);
    } catch (err) {
      if (err.status === 404) dropped.push(code);
      else throw err;
    }
  }
  return dropped;
}

/** After a price list change, drop sizes or toppings that are no longer on the menu. */
function sanitizeLines() {
  let removed = false;
  for (const line of state.lines) {
    if (!state.catalog.sizes.has(line.sizeId)) {
      line.sizeId = state.menu.sizes[0]?.id ?? "";
      removed = true;
    }
    for (const id of [...line.toppingIds]) {
      if (!state.catalog.toppings.has(id)) {
        line.toppingIds.delete(id);
        removed = true;
      }
    }
  }
  return removed;
}

async function addPromo(raw) {
  const code = raw.trim().toUpperCase();
  const message = $("#promo-message");
  message.textContent = "";
  if (!code) {
    message.textContent = "Enter a promo code.";
    return;
  }
  if (state.promoCodes.includes(code)) {
    message.textContent = `${code} is already applied.`;
    return;
  }

  // One lookup per code the customer applies; then it's priced locally like everything else.
  try {
    const dropped = await loadPromoRules([code]);
    if (dropped.length) {
      message.textContent = `'${raw.trim()}' is not a valid promo code.`;
      return;
    }
  } catch (err) {
    message.textContent = `Couldn't check that code. ${err.message}`;
    return;
  }

  state.promoCodes.push(code);
  recompute();

  // A code that can't be combined with one already applied comes back off, with the reason.
  const problems = state.errors?.promoCodes;
  if (problems?.length) {
    state.promoCodes = state.promoCodes.filter((c) => c !== code);
    recompute();
    message.textContent = problems.join(" ");
  } else {
    $("#promo-input").value = "";
  }
  renderPromos();
  renderSummary();
}

function setPriceNotice(text, { requireAcknowledgement = false } = {}) {
  const el = $("#price-notice");
  el.innerHTML = text
    ? `<p>${escapeHtml(text)}</p>` +
      (requireAcknowledgement ? `<button type="button" class="secondary" data-action="ack-prices">OK, I've reviewed the new total</button>` : "")
    : "";
  el.hidden = !text;
}

// ---------------------------------------------------------------- submit / update

async function submit() {
  if (!canSubmit()) return;
  const request = buildServerRequest();
  const onRetry = (attempt, attempts) =>
    setSubmitStatus(`Connection problem. Trying again (attempt ${attempt} of ${attempts})…`);

  state.busy = true;
  renderSummary();
  setPriceNotice("");
  setSubmitStatus(state.editingOrderId ? "Saving your changes…" : "Placing your order…");

  try {
    let order;
    if (state.editingOrderId) {
      ({ data: order } = await api.updateOrder(state.editingOrderId, request, onRetry));
      setSubmitStatus("");
      showOrder(order, "Your changes were saved.");
    } else {
      // One Idempotency-Key per order. If the customer presses Place order again after a
      // timeout, the same key is sent, so the service returns the existing order instead of
      // making a second one. If they changed the order in between, it's a new order: new key.
      const body = JSON.stringify(request);
      let pending = storage.getSession(PENDING_SUBMIT_KEY);
      if (!pending || pending.body !== body) {
        pending = { key: crypto.randomUUID(), body };
        storage.setSession(PENDING_SUBMIT_KEY, pending);
      }
      ({ data: order } = await api.submitOrder(request, pending.key, onRetry));
      storage.removeSession(PENDING_SUBMIT_KEY);
      setSubmitStatus("");
      showOrder(order, "Your order was placed.");
    }
    resetBuilder();
  } catch (err) {
    if (err.status === 409 && err.data?.type === api.PRICE_CHANGED) {
      await handlePriceChanged(err.data, request.expectedTotalCents);
    } else if (err.status === 400 && err.errors) {
      state.errors = err.errors;
      state.quote = null;
      setSubmitStatus("Please fix the problems highlighted in your order.", true);
    } else if (err.status === 0 || err.retryable) {
      setSubmitStatus(
        `${err.message} We couldn't confirm your order went through. Press the button again to retry. ` +
        "You won't be charged twice.", true);
    } else {
      setSubmitStatus(err.message, true);
      if (state.editingOrderId && err.status === 409) refreshOrder();
    }
  } finally {
    state.busy = false;
    renderSummary();
  }
}

/**
 * The server priced the order differently from what the customer saw (prices changed since the
 * page loaded). Nothing was saved. Reload prices, redraw, and ask the customer to review.
 */
async function handlePriceChanged(problem, shownTotal) {
  setSubmitStatus("");
  const serverTotal = problem.quote?.totals?.totalCents;
  try {
    const { after, dropped, removedItems } = await reloadPrices();
    const notes = [];
    if (dropped.length) notes.push(`${dropped.join(", ")} is no longer available and was removed.`);
    if (removedItems) notes.push("Some items are no longer on the menu and were removed.");

    if (after !== null && after === serverTotal) {
      setPriceNotice(
        `Prices have changed since you opened this page. Your new total is ${formatCents(after)} ` +
        `(it was ${formatCents(shownTotal)}). ${notes.join(" ")} Please review your order and press the button again.`);
    } else {
      setPriceNotice(
        `Prices have changed since you opened this page. ${notes.join(" ")} ` +
        "Please review your order and press the button again.");
    }
  } catch (reloadErr) {
    setPriceNotice(`Prices have changed, and the new prices couldn't be loaded (${reloadErr.message}). Please reload the page.`);
  }
}

function canSubmit() {
  return Boolean(state.quote) && !state.busy && !state.errors && !state.priceReviewNeeded;
}

function setSubmitStatus(text, isError = false) {
  const el = $("#submit-status");
  el.textContent = text;
  el.classList.toggle("error", isError);
}

// ---------------------------------------------------------------- order status

async function loadOrder(id, { quiet = false } = {}) {
  try {
    const { data } = await api.getOrder(id);
    showOrder(data);
  } catch (err) {
    if (err.status === 404) {
      if (storage.get(LAST_ORDER_KEY) === id) storage.remove(LAST_ORDER_KEY);
      if (!quiet) $("#lookup-message").textContent = "No order was found with that ID.";
    } else if (!quiet) {
      $("#lookup-message").textContent = err.message;
    }
  }
}

function showOrder(order, message = "") {
  state.currentOrder = order;
  storage.set(LAST_ORDER_KEY, order.id);
  renderOrder(message);
  schedulePoll();
}

async function refreshOrder() {
  if (!state.currentOrder) return;
  try {
    const { data } = await api.getOrder(state.currentOrder.id);
    const statusChanged = data.status !== state.currentOrder.status;
    state.currentOrder = data;
    renderOrder(statusChanged ? `Status updated: ${STATUS_LABELS[data.status]}.` : "");
    if (state.editingOrderId === data.id && data.status !== "NotStarted") {
      setSubmitStatus("The kitchen has started this order, so it can no longer be changed.", true);
    }
  } catch (err) {
    setOrderMessage(`Couldn't refresh the status: ${err.message}`, true);
  }
  schedulePoll();
}

function schedulePoll() {
  clearTimeout(pollTimer);
  if (state.currentOrder && !TERMINAL.has(state.currentOrder.status)) {
    pollTimer = setTimeout(refreshOrder, POLL_MS);
  }
}

async function onOrderViewClick(e) {
  const action = e.target.closest("[data-action]")?.dataset.action;
  const order = state.currentOrder;
  if (!action || !order) return;

  if (action === "refresh") {
    refreshOrder();
  } else if (action === "edit") {
    try {
      await loadIntoBuilder(order);
    } catch (err) {
      setOrderMessage(`Couldn't load this order for editing: ${err.message}`, true);
    }
  } else if (action === "cancel") {
    if (!window.confirm("Cancel this order? This can't be undone.")) return;
    setOrderMessage("Cancelling…");
    try {
      const { data } = await api.cancelOrder(order.id, (attempt, attempts) =>
        setOrderMessage(`Connection problem. Trying again (attempt ${attempt} of ${attempts})…`));
      state.currentOrder = data;
      if (state.editingOrderId === data.id) resetBuilder();
      renderOrder("Your order was cancelled.");
      schedulePoll();
    } catch (err) {
      setOrderMessage(err.message, true);
      if (err.status === 409) refreshOrder();
    }
  } else if (action === "close") {
    clearTimeout(pollTimer);
    state.currentOrder = null;
    storage.remove(LAST_ORDER_KEY);
    $("#order-view").hidden = true;
  }
}

function setOrderMessage(text, isError = false) {
  const el = $("#order-message");
  if (!el) return;
  el.textContent = text;
  el.classList.toggle("error", isError);
}

// ---------------------------------------------------------------- rendering

function renderAll() {
  renderLines();
  renderTip();
  renderPromos();
  renderSummary();
}

function renderLines() {
  const container = $("#lines");
  if (state.lines.length === 0) {
    container.innerHTML = `<p class="muted">Your order is empty. Add a pizza to get started.</p>`;
    return;
  }
  container.innerHTML = state.lines.map(lineHtml).join("");
}

function lineHtml(line, index) {
  const sizes = state.menu.sizes.map((s) =>
    `<option value="${escapeHtml(s.id)}"${s.id === line.sizeId ? " selected" : ""}>${escapeHtml(s.name)} (${formatCents(s.basePriceCents)})</option>`).join("");

  const categories = state.menu.toppingCategories.map((c) => `
    <fieldset class="topping-group">
      <legend>${escapeHtml(c.name)} toppings <span class="muted">+${escapeHtml(c.pricePercentOfBase)}% of the pizza's base price each</span></legend>
      ${c.toppings.map((t) => `
        <label class="topping">
          <input type="checkbox" data-topping="${escapeHtml(t.id)}"${line.toppingIds.has(t.id) ? " checked" : ""}>
          ${escapeHtml(t.name)}
        </label>`).join("")}
    </fieldset>`).join("");

  return `
    <article class="line" data-key="${line.key}">
      <div class="line-head">
        <h3>Pizza ${index + 1}</h3>
        <label>Size <select data-field="size">${sizes}</select></label>
        <label>Quantity <input type="number" data-field="quantity" min="1" max="100" step="1" inputmode="numeric" value="${escapeHtml(line.quantity)}"></label>
        <span class="line-price"></span>
        <button type="button" class="link danger" data-action="remove-line">Remove</button>
      </div>
      <div class="toppings">${categories}</div>
      <p class="error line-error"></p>
    </article>`;
}

function renderTip() {
  document.querySelectorAll("input[name='tip-type']").forEach((r) => { r.checked = r.value === state.tipType; });
  const input = $("#tip-value");
  input.value = currentTipValue();
  input.placeholder = TIP_DEFAULTS[state.tipType];
  $("#tip-prefix").hidden = state.tipType !== "Amount";
  $("#tip-suffix").hidden = state.tipType !== "Percent";
}

function renderPromos() {
  $("#promo-chips").innerHTML = state.promoCodes.map((code) => `
    <span class="chip">${escapeHtml(code)}
      <button type="button" class="chip-remove" data-remove-promo="${escapeHtml(code)}" aria-label="Remove ${escapeHtml(code)}">×</button>
    </span>`).join("");
}

function errorsFor(key) {
  return state.errors?.[key] ?? [];
}

function renderSummary() {
  const q = state.quote;

  // Per-line prices and problems
  document.querySelectorAll(".line").forEach((card, i) => {
    const priced = q?.lineItems[i];
    card.querySelector(".line-price").textContent = priced
      ? `${priced.quantity} × ${formatCents(priced.unitPriceCents)} = ${formatCents(priced.lineTotalCents)}`
      : "";
    const messages = Object.entries(state.errors ?? {})
      .filter(([key]) => key.startsWith(`lineItems[${i}]`))
      .flatMap(([, list]) => list);
    card.querySelector(".line-error").textContent = messages.join(" ");
    card.classList.toggle("has-error", messages.length > 0);
  });

  $("#lines-error").textContent = errorsFor("lineItems").join(" ");
  $("#tip-error").textContent = [...errorsFor("tip.value"), ...errorsFor("tip.type")].join(" ");
  $("#promo-error").textContent = errorsFor("promoCodes").join(" ");
  $("#promo-notes").textContent = (q?.promos ?? []).filter((p) => !p.applied && p.message).map((p) => p.message).join(" ");

  // Totals
  const totals = $("#totals");
  if (q) {
    totals.innerHTML = totalsTable(q.lineItems, q.promos, q.totals);
  } else if (state.errors) {
    totals.innerHTML = `<p class="muted">Fix the problems highlighted in your order to see the total.</p>`;
  } else {
    totals.innerHTML = `<p class="muted">Loading prices…</p>`;
  }

  // Description, on request
  $("#describe-btn").textContent = state.showDescription ? "Hide description" : "Describe order";
  const description = $("#description");
  description.hidden = !state.showDescription;
  description.textContent = q ? q.description : "The description will appear once the order is valid.";

  // Buttons
  $("#builder-title").textContent = state.editingOrderId ? "Change your order" : "Build your order";
  const submitBtn = $("#submit-btn");
  submitBtn.disabled = !canSubmit();
  const label = state.editingOrderId ? "Save changes" : "Place order";
  submitBtn.textContent = state.priceReviewNeeded
    ? "Review the new total above first"
    : q ? `${label} · ${formatCents(q.totals.totalCents)}` : label;
  $("#discard-btn").hidden = !state.editingOrderId;
}

function totalsTable(lineItems, promos, totals) {
  const row = (label, cents, cls = "") =>
    `<tr class="${cls}"><th scope="row">${escapeHtml(label)}</th><td>${formatCents(cents)}</td></tr>`;
  const applied = promos.filter((p) => p.applied).map((p) => p.code).join(", ");

  return `<table class="totals">
    ${lineItems.map((l) => row(
      `${l.quantity} × ${l.sizeName}${l.toppings.length ? ` (${l.toppings.map((t) => t.name).join(", ")})` : ""}`,
      l.lineTotalCents, "item")).join("")}
    ${row("Subtotal", totals.subtotalCents, "subtotal")}
    ${totals.discountCents > 0 ? row(`Discount (${applied})`, -totals.discountCents, "discount") : ""}
    ${row("Tax", totals.taxCents)}
    ${row("Tip", totals.tipCents)}
    ${row("Total", totals.totalCents, "total")}
  </table>`;
}

const STATUS_HINTS = {
  NotStarted: "The kitchen hasn't started this order yet, so you can still change or cancel it.",
  Started: "The kitchen is making your order. It can no longer be changed or cancelled.",
  ReadyForPickup: "Your order is ready for pickup!",
  Delivered: "Your order has been delivered. Enjoy!",
  Cancelled: "This order was cancelled.",
};

function renderOrder(message = "") {
  const o = state.currentOrder;
  const view = $("#order-view");
  const modifiable = o.status === "NotStarted";

  view.innerHTML = `
    <div class="order-head">
      <h2>Your order</h2>
      <span class="status status-${escapeHtml(o.status)}">${escapeHtml(STATUS_LABELS[o.status] ?? o.status)}</span>
    </div>
    <p>Order ID: <code>${escapeHtml(o.id)}</code></p>
    <p class="muted">${escapeHtml(STATUS_HINTS[o.status] ?? "")}</p>
    <pre class="description">${escapeHtml(o.description)}</pre>
    ${totalsTable(o.lineItems, o.promos, o.totals)}
    ${o.promos.filter((p) => !p.applied && p.message).map((p) => `<p class="note">${escapeHtml(p.message)}</p>`).join("")}
    <div class="actions">
      <button type="button" class="secondary" data-action="refresh">Refresh status</button>
      ${modifiable ? `<button type="button" class="secondary" data-action="edit">Change order</button>` : ""}
      ${modifiable ? `<button type="button" class="danger-button" data-action="cancel">Cancel order</button>` : ""}
      <button type="button" class="link" data-action="close">Close</button>
    </div>
    <p id="order-message" role="status"></p>`;
  view.hidden = false;
  setOrderMessage(message);
}

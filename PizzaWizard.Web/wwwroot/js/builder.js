import * as api from "./api.js";

const { formatCents, escapeHtml, STATUS_LABELS } = api;
const $ = (selector) => document.querySelector(selector);

const QUOTE_DELAY_MS = 250;
const POLL_MS = 5000;
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const TERMINAL = new Set(["Delivered", "Cancelled"]);
const TIP_DEFAULTS = { Amount: "0.00", Percent: "0" };

const state = {
  menu: null,
  lines: [],              // { key, sizeId, quantity (as typed), toppingIds: Set }
  tipType: "Amount",
  tipValues: { ...TIP_DEFAULTS }, // what the customer typed for each mode, so switching back keeps it
  promoCodes: [],
  quote: null,            // last quote from the service: the only source of prices shown
  errors: null,           // validation errors keyed like the service's: "lineItems[0].quantity"
  quoteFailure: null,     // network/service problem getting a quote
  quoting: false,
  showDescription: false,
  busy: false,
  editingOrderId: null,
  currentOrder: null,
};

let nextLineKey = 1;
let quoteTimer = null;
let quoteSeq = 0;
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
    state.menu = data;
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

  $("#totals").addEventListener("click", (e) => {
    if (e.target.closest("[data-action='retry-quote']")) runQuote();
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
  $("#promo-input").value = "";
  $("#promo-message").textContent = "";
  renderAll();
  runQuote();
}

function loadIntoBuilder(order) {
  state.lines = order.lineItems.map((l) => newLine(l.sizeId, l.quantity, l.toppings.map((t) => t.id)));
  state.tipType = order.tip.type;
  state.tipValues = { ...TIP_DEFAULTS };
  state.tipValues[order.tip.type] = order.tip.type === "Amount"
    ? Number(order.tip.value).toFixed(2)
    : String(order.tip.value);
  state.promoCodes = order.promos.map((p) => p.code);
  state.editingOrderId = order.id;
  $("#promo-message").textContent = "";
  renderAll();
  runQuote();
  $(".builder").scrollIntoView({ behavior: "smooth" });
}

function buildRequest() {
  return {
    lineItems: state.lines.map((l) => ({
      sizeId: l.sizeId,
      quantity: Number(l.quantity),
      toppingIds: [...l.toppingIds],
    })),
    tip: { type: state.tipType, value: Number(currentTipValue()) },
    promoCodes: [...state.promoCodes],
  };
}

/** Catches input that can't even be sent as a number. Everything else is validated by the service. */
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

// ---------------------------------------------------------------- running total

/** Every change re-prices the order through the service, so the total shown is the total charged. */
function orderChanged() {
  state.quoting = true;
  renderSummary();
  clearTimeout(quoteTimer);
  quoteTimer = setTimeout(runQuote, QUOTE_DELAY_MS);
}

async function runQuote() {
  clearTimeout(quoteTimer);
  const seq = ++quoteSeq;

  const localErrors = validateLocally();
  if (localErrors) {
    Object.assign(state, { quote: null, errors: localErrors, quoteFailure: null, quoting: false });
    renderSummary();
    return;
  }

  state.quoting = true;
  renderSummary();
  try {
    const { data } = await api.quote(buildRequest());
    if (seq !== quoteSeq) return; // a newer change is already being priced
    Object.assign(state, { quote: data, errors: null, quoteFailure: null });
  } catch (err) {
    if (seq !== quoteSeq) return;
    state.quote = null;
    if (err.status === 400 && err.errors) {
      state.errors = err.errors;
      state.quoteFailure = null;
    } else {
      state.errors = null;
      state.quoteFailure = err.message;
    }
  }
  state.quoting = false;
  renderSummary();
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

  state.promoCodes.push(code);
  renderPromos();
  await runQuote();

  // If the service rejects the code (unknown, or can't be combined), take it back off and say why.
  const problems = state.errors?.promoCodes;
  if (problems?.length) {
    state.promoCodes = state.promoCodes.filter((c) => c !== code);
    renderPromos();
    await runQuote();
    message.textContent = problems.join(" ");
  } else {
    $("#promo-input").value = "";
  }
}

// ---------------------------------------------------------------- submit / update

async function submit() {
  if (!canSubmit()) return;
  const request = buildRequest();
  const onRetry = (attempt, attempts) =>
    setSubmitStatus(`Connection problem. Trying again (attempt ${attempt} of ${attempts})…`);

  state.busy = true;
  renderSummary();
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
    if (err.status === 400 && err.errors) {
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

function canSubmit() {
  return Boolean(state.quote) && !state.quoting && !state.busy && !state.errors;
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
    loadIntoBuilder(order);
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
  totals.classList.toggle("updating", state.quoting);
  if (q) {
    totals.innerHTML = totalsTable(q.lineItems, q.promos, q.totals);
  } else if (state.errors) {
    totals.innerHTML = `<p class="muted">Fix the problems highlighted in your order to see the total.</p>`;
  } else if (state.quoteFailure) {
    totals.innerHTML = `<p class="error">${escapeHtml(state.quoteFailure)}</p>
      <button type="button" class="link" data-action="retry-quote">Try again</button>`;
  } else {
    totals.innerHTML = `<p class="muted">Calculating…</p>`;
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
  submitBtn.textContent = q && !state.quoting ? `${label} · ${formatCents(q.totals.totalCents)}` : label;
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

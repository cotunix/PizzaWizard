import * as api from "./api.js";

const { escapeHtml, formatCents, parseUtc, STATUS_LABELS } = api;
const $ = (selector) => document.querySelector(selector);

const NEXT_STEP = {
  NotStarted: { status: "Started", label: "Start" },
  Started: { status: "ReadyForPickup", label: "Mark ready for pickup" },
  ReadyForPickup: { status: "Delivered", label: "Mark delivered" },
};
const ACTIVE = new Set(["NotStarted", "Started", "ReadyForPickup"]);
const REFRESH_MS = 5000;

let orders = [];
let timer = null;

$("#filter").addEventListener("change", render);
$("#refresh").addEventListener("click", load);
$("#orders").addEventListener("click", async (e) => {
  const button = e.target.closest("button[data-id]");
  if (!button) return;
  button.disabled = true;
  try {
    await api.setStatus(button.dataset.id, button.dataset.next);
    setMessage("");
  } catch (err) {
    setMessage(err.message);
  }
  load();
});

load();

async function load() {
  clearTimeout(timer);
  try {
    ({ data: orders } = await api.listOrders());
    setMessage("");
    render();
  } catch (err) {
    setMessage(`Couldn't load orders: ${err.message}`);
  }
  timer = setTimeout(load, REFRESH_MS);
}

function render() {
  const filter = $("#filter").value;
  const shown = orders.filter((o) =>
    filter === "all" ? true : filter === "active" ? ACTIVE.has(o.status) : o.status === filter);

  if (shown.length === 0) {
    $("#orders").innerHTML = `<p class="muted">No orders to show.</p>`;
    return;
  }

  $("#orders").innerHTML = `
    <table class="kitchen">
      <thead><tr><th>Placed</th><th>Order</th><th>Pizzas</th><th>Total</th><th>Status</th><th></th></tr></thead>
      <tbody>
        ${shown.map((o) => {
          const next = NEXT_STEP[o.status];
          return `<tr>
            <td>${escapeHtml(parseUtc(o.createdAtUtc).toLocaleTimeString())}</td>
            <td><code title="${escapeHtml(o.id)}">${escapeHtml(o.id.slice(0, 8))}</code></td>
            <td class="pre">${escapeHtml(o.description)}</td>
            <td>${formatCents(o.totals.totalCents)}</td>
            <td><span class="status status-${escapeHtml(o.status)}">${escapeHtml(STATUS_LABELS[o.status] ?? o.status)}</span></td>
            <td>${next ? `<button type="button" class="secondary" data-id="${escapeHtml(o.id)}" data-next="${next.status}">${next.label}</button>` : ""}</td>
          </tr>`;
        }).join("")}
      </tbody>
    </table>`;
}

function setMessage(text) {
  $("#kitchen-message").textContent = text;
}

// Client for the PizzaWizard order service. All prices come from the service. The UI reads only
// the *Cents fields (whole numbers, exact in JavaScript) and divides by 100 just to display them.
import { API_BASE_URL } from "/config.js";

const TIMEOUT_MS = 8000;

export const STATUS_LABELS = {
  NotStarted: "Not started",
  Started: "Started",
  ReadyForPickup: "Ready for pickup",
  Delivered: "Delivered",
  Cancelled: "Cancelled",
};

const currency = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });

/** Display-only: integer cents to "$12.34". Do any arithmetic on the cents, never on the result. */
export const formatCents = (cents) => currency.format(cents / 100);

export function escapeHtml(value) {
  return String(value ?? "").replace(/[&<>"']/g, (c) =>
    ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
}

/** The service stores UTC times; add a Z if the string has no zone so the browser doesn't read it as local. */
export function parseUtc(value) {
  return new Date(/Z$|[+-]\d\d:\d\d$/.test(value) ? value : `${value}Z`);
}

export class ApiError extends Error {
  constructor(message, { status = 0, errors = null, retryable = false } = {}) {
    super(message);
    this.name = "ApiError";
    this.status = status;       // 0 = no response (network error or timeout)
    this.errors = errors;       // validation errors: { "lineItems[0].quantity": ["..."] }
    this.retryable = retryable; // safe to try the same request again
  }
}

async function request(method, path, { body, headers = {} } = {}) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), TIMEOUT_MS);
  let response;
  try {
    response = await fetch(`${API_BASE_URL}${path}`, {
      method,
      headers: body === undefined ? headers : { "Content-Type": "application/json", ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: controller.signal,
    });
  } catch (err) {
    const timedOut = err?.name === "AbortError";
    throw new ApiError(
      timedOut ? "The order service took too long to respond." : "Couldn't reach the order service. Check your connection.",
      { retryable: true });
  } finally {
    clearTimeout(timer);
  }

  let data = null;
  const text = await response.text();
  if (text) {
    try { data = JSON.parse(text); } catch { data = null; }
  }

  if (!response.ok) {
    throw new ApiError(
      data?.detail || data?.title || `The order service returned an error (${response.status}).`,
      {
        status: response.status,
        errors: data?.errors ?? null,
        retryable: response.status >= 500 || response.status === 408 || response.status === 429,
      });
  }
  return { status: response.status, data };
}

/**
 * Repeats a request after network errors, timeouts and 5xx responses, with backoff.
 * Only used for requests that are safe to repeat: GET, PUT, cancel, and submit with the same
 * Idempotency-Key.
 */
export async function withRetry(operation, { attempts = 4, onRetry } = {}) {
  for (let attempt = 1; ; attempt++) {
    try {
      return await operation();
    } catch (err) {
      if (!(err instanceof ApiError) || !err.retryable || attempt >= attempts) throw err;
      onRetry?.(attempt + 1, attempts);
      await new Promise((resolve) => setTimeout(resolve, 400 * 2 ** (attempt - 1)));
    }
  }
}

export const getMenu = () => request("GET", "/api/menu");

export const quote = (order) => request("POST", "/api/orders/quote", { body: order });

export const submitOrder = (order, idempotencyKey, onRetry) =>
  withRetry(() => request("POST", "/api/orders", { body: order, headers: { "Idempotency-Key": idempotencyKey } }), { onRetry });

export const getOrder = (id) => request("GET", `/api/orders/${encodeURIComponent(id)}`);

export const updateOrder = (id, order, onRetry) =>
  withRetry(() => request("PUT", `/api/orders/${encodeURIComponent(id)}`, { body: order }), { onRetry });

export const cancelOrder = (id, onRetry) =>
  withRetry(() => request("POST", `/api/orders/${encodeURIComponent(id)}/cancel`), { onRetry });

export const listOrders = () => request("GET", "/api/kitchen/orders");

export const setStatus = (id, status, onRetry) =>
  withRetry(() => request("PUT", `/api/kitchen/orders/${encodeURIComponent(id)}/status`, { body: { status } }), { onRetry });

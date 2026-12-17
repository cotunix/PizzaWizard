// Client for the PizzaWizard order service. Money is always whole cents (the *Cents fields);
// dollars are only produced for display, by formatCents.
import { API_BASE_URL } from "/config.js";
export { formatCents } from "./pricing.js";

const TIMEOUT_MS = 8000;

export const STATUS_LABELS = {
  NotStarted: "Not started",
  Started: "Started",
  ReadyForPickup: "Ready for pickup",
  Delivered: "Delivered",
  Cancelled: "Cancelled",
};

/** Problem type the service returns when an order's total isn't what the customer was shown. */
export const PRICE_CHANGED = "/problems/price-changed";

export function escapeHtml(value) {
  return String(value ?? "").replace(/[&<>"']/g, (c) =>
    ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
}

/** The service stores UTC times; add a Z if the string has no zone so the browser doesn't read it as local. */
export function parseUtc(value) {
  return new Date(/Z$|[+-]\d\d:\d\d$/.test(value) ? value : `${value}Z`);
}

export class ApiError extends Error {
  constructor(message, { status = 0, errors = null, retryable = false, data = null } = {}) {
    super(message);
    this.name = "ApiError";
    this.status = status;       // 0 = no response (network error or timeout)
    this.errors = errors;       // validation errors: { "lineItems[0].quantity": ["..."] }
    this.retryable = retryable; // safe to try the same request again
    this.data = data;           // the full problem response, e.g. { type, detail, quote }
  }
}

async function request(method, path, { body, headers = {}, cache = "default" } = {}) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), TIMEOUT_MS);
  let response;
  try {
    response = await fetch(`${API_BASE_URL}${path}`, {
      method,
      headers: body === undefined ? headers : { "Content-Type": "application/json", ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: controller.signal,
      cache,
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
        data,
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

/**
 * The price list. The service sends an ETag, so the browser's cache rechecks it cheaply:
 * an unchanged price list comes back as a small 304. revalidate forces that check.
 */
export const getMenu = ({ revalidate = false } = {}) =>
  request("GET", "/api/menu", { cache: revalidate ? "no-cache" : "default" });

/** One promo code's rule, looked up when the customer applies it (404 if there's no such code). */
export const getPromoCode = (code) => request("GET", `/api/promo-codes/${encodeURIComponent(code)}`);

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

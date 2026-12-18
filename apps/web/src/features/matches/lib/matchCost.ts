/**
 * Pure formatting and form-input validation helpers for optional in-app match
 * cost tracking. Performs zero cost-splitting arithmetic: per-player shares and
 * reconciliation totals come solely from the backend.
 */
import type { CurrencyCode } from './wireEnums';

export const MATCH_COST_MAX = 10_000;
export const PAYMENT_NOTES_MAX_LENGTH = 500;
export const DEFAULT_CURRENCY: CurrencyCode = 'GBP';

export type CostInputProblem =
  | 'cost-invalid'
  | 'cost-negative'
  | 'cost-too-high'
  | 'cost-precision'
  | 'notes-too-long';

export const CURRENCY_OPTIONS: readonly { readonly value: CurrencyCode; readonly label: string }[] = [
  { value: 'GBP', label: 'GBP (£)' },
  { value: 'EUR', label: 'EUR (€)' },
  { value: 'USD', label: 'USD ($)' },
];

const CURRENCY_FORMATTERS: Record<CurrencyCode, Intl.NumberFormat> = {
  GBP: new Intl.NumberFormat('en-GB', { style: 'currency', currency: 'GBP', minimumFractionDigits: 2, maximumFractionDigits: 2 }),
  EUR: new Intl.NumberFormat('en-GB', { style: 'currency', currency: 'EUR', minimumFractionDigits: 2, maximumFractionDigits: 2 }),
  USD: new Intl.NumberFormat('en-GB', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 2 }),
};

const COST_PATTERN = /^\d+(?:\.\d+)?$/;

/** Format a server-supplied monetary amount using tabular-ready currency symbols. */
export function formatMoney(amount: number, currency: CurrencyCode): string {
  return CURRENCY_FORMATTERS[currency].format(amount);
}

/**
 * Parse the optional total-cost text field.
 * Blank or zero returns `null` (free match).
 */
export function parseCostInput(
  raw: string,
): { readonly ok: true; readonly value: number | null } | { readonly ok: false; readonly problem: CostInputProblem } {
  const trimmed = raw.trim();
  if (trimmed === '') {
    return { ok: true, value: null };
  }

  if (trimmed.startsWith('-')) {
    return { ok: false, problem: 'cost-negative' };
  }

  if (!COST_PATTERN.test(trimmed)) {
    return { ok: false, problem: 'cost-invalid' };
  }

  const decimalPart = trimmed.split('.')[1];
  if (decimalPart !== undefined && decimalPart.length > 2) {
    return { ok: false, problem: 'cost-precision' };
  }

  const numeric = Number(trimmed);
  if (!Number.isFinite(numeric)) {
    return { ok: false, problem: 'cost-invalid' };
  }

  if (numeric === 0) {
    return { ok: true, value: null };
  }

  if (numeric > MATCH_COST_MAX) {
    return { ok: false, problem: 'cost-too-high' };
  }

  return { ok: true, value: numeric };
}

/** Validate optional plain-text payment notes. */
export function validatePaymentNotes(
  raw: string,
): { readonly ok: true; readonly value: string | null } | { readonly ok: false; readonly problem: CostInputProblem } {
  const trimmed = raw.trim();
  if (trimmed === '') {
    return { ok: true, value: null };
  }
  if (trimmed.length > PAYMENT_NOTES_MAX_LENGTH) {
    return { ok: false, problem: 'notes-too-long' };
  }
  return { ok: true, value: trimmed };
}

/** Whether a match state permits toggling individual participants paid/unpaid. */
export function paymentTrackingActiveForState(state: string): boolean {
  return state === 'Confirmed' || state === 'TeamsRolled' || state === 'InProgress' || state === 'Completed';
}

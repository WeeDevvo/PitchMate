import { describe, expect, it } from 'vitest';

import {
  formatMoney,
  parseCostInput,
  paymentTrackingActiveForState,
  validatePaymentNotes,
} from './matchCost';

describe('matchCost helpers', () => {
  it('formats GBP, EUR, and USD amounts with two decimal places', () => {
    expect(formatMoney(60, 'GBP')).toBe('£60.00');
    expect(formatMoney(6.5, 'EUR')).toBe('€6.50');
    expect(formatMoney(12.34, 'USD')).toBe('US$12.34');
  });

  it('parses blank or zero cost as null (free match)', () => {
    expect(parseCostInput('')).toEqual({ ok: true, value: null });
    expect(parseCostInput('   ')).toEqual({ ok: true, value: null });
    expect(parseCostInput('0')).toEqual({ ok: true, value: null });
    expect(parseCostInput('0.00')).toEqual({ ok: true, value: null });
  });

  it('accepts valid positive amounts up to 10,000 with at most 2 decimals', () => {
    expect(parseCostInput('60')).toEqual({ ok: true, value: 60 });
    expect(parseCostInput('45.5')).toEqual({ ok: true, value: 45.5 });
    expect(parseCostInput('10000.00')).toEqual({ ok: true, value: 10000 });
  });

  it('rejects negative, malformed, excessive, or over-precise amounts', () => {
    expect(parseCostInput('-5')).toEqual({ ok: false, problem: 'cost-negative' });
    expect(parseCostInput('abc')).toEqual({ ok: false, problem: 'cost-invalid' });
    expect(parseCostInput('10000.01')).toEqual({ ok: false, problem: 'cost-too-high' });
    expect(parseCostInput('10.123')).toEqual({ ok: false, problem: 'cost-precision' });
  });

  it('validates and trims optional payment notes', () => {
    expect(validatePaymentNotes('   ')).toEqual({ ok: true, value: null });
    expect(validatePaymentNotes('  Monzo @sam  ')).toEqual({ ok: true, value: 'Monzo @sam' });
    expect(validatePaymentNotes('x'.repeat(501))).toEqual({ ok: false, problem: 'notes-too-long' });
  });

  it('enables payment tracking checklist only from Confirmed through Completed', () => {
    expect(paymentTrackingActiveForState('GatheringAvailability')).toBe(false);
    expect(paymentTrackingActiveForState('Cancelled')).toBe(false);
    expect(paymentTrackingActiveForState('Confirmed')).toBe(true);
    expect(paymentTrackingActiveForState('TeamsRolled')).toBe(true);
    expect(paymentTrackingActiveForState('InProgress')).toBe(true);
    expect(paymentTrackingActiveForState('Completed')).toBe(true);
  });
});

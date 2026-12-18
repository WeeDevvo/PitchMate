import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import {
  ADD_COST_LABEL,
  COST_CHECKLIST_HEADING,
  EDIT_COST_LABEL,
  SAVE_COST_LABEL,
  clearCostWarning,
} from '../lib/messages';
import { confirmedMatch, playerId, success } from '../testing/matchesFixtures';
import { MatchCostPanel } from './MatchCostPanel';

function pricedMatch() {
  return confirmedMatch(2, {
    state: 'Completed',
    callerIsParticipant: true,
    callerIsPaid: true,
    cost: {
      totalCost: 20,
      currency: 'GBP',
      perPlayerShare: 10,
      paymentNotes: 'Monzo ref: Pitch 2',
    },
    paymentSummary: {
      collectedAmount: 10,
      outstandingAmount: 10,
      paidCount: 1,
      unpaidCount: 1,
    },
    participants: [
      {
        membershipId: playerId(0),
        displayName: 'Alex',
        isGuest: false,
        rosterPosition: 0,
        isPaid: true,
        paidAtMs: Date.parse('2030-03-04T20:00:00.000Z'),
      },
      {
        membershipId: playerId(1),
        displayName: 'Guest Sam',
        isGuest: true,
        rosterPosition: 1,
        isPaid: false,
        paidAtMs: null,
      },
    ],
  });
}

describe('MatchCostPanel', () => {
  it('renders nothing for a plain member on a free match', () => {
    const { container } = render(
      <MatchCostPanel
        match={confirmedMatch(2)}
        organiser={false}
        updateCost={vi.fn()}
        setPaymentStatus={vi.fn()}
        onSettled={vi.fn()}
      />,
    );
    expect(container).toBeEmptyDOMElement();
  });

  it('offers Add pitch cost to an organiser on a free match', () => {
    render(
      <MatchCostPanel
        match={confirmedMatch(2)}
        organiser
        updateCost={vi.fn()}
        setPaymentStatus={vi.fn()}
        onSettled={vi.fn()}
      />,
    );
    expect(screen.getByRole('button', { name: ADD_COST_LABEL })).toBeInTheDocument();
  });

  it('shows plain members cost, share, notes, and own badge only (no checklist or summary)', () => {
    const match = {
      ...pricedMatch(),
      paymentSummary: null,
      callerIsPaid: false,
      participants: pricedMatch().participants.map((p) => ({ ...p, isPaid: null, paidAtMs: null })),
    };

    render(
      <MatchCostPanel
        match={match}
        organiser={false}
        updateCost={vi.fn()}
        setPaymentStatus={vi.fn()}
        onSettled={vi.fn()}
      />,
    );

    expect(screen.getByText('£20.00')).toBeInTheDocument();
    expect(screen.getByText('£10.00 · 2 players')).toBeInTheDocument();
    expect(screen.getByText('Monzo ref: Pitch 2')).toBeInTheDocument();
    expect(screen.getByText('Unpaid')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: COST_CHECKLIST_HEADING })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: EDIT_COST_LABEL })).not.toBeInTheDocument();
  });

  it('allows an organiser to toggle a guest payment status and announces the update', async () => {
    const setPaymentStatus = vi.fn(async () => success<void>(undefined));
    const onSettled = vi.fn();

    render(
      <MatchCostPanel
        match={pricedMatch()}
        organiser
        updateCost={vi.fn()}
        setPaymentStatus={setPaymentStatus}
        onSettled={onSettled}
      />,
    );

    expect(screen.getByText('£10.00 / £20.00 collected · 1 player pending')).toBeInTheDocument();

    const guestSwitch = screen.getByRole('switch', { name: 'Guest Sam: Unpaid' });
    await userEvent.click(guestSwitch);

    await waitFor(() => {
      expect(setPaymentStatus).toHaveBeenCalledWith(playerId(1), true, expect.any(AbortSignal));
    });
    expect(onSettled).toHaveBeenCalledTimes(1);
    expect(screen.getByText('Guest Sam marked as Paid.')).toBeInTheDocument();
  });

  it('warns organiser before clearing cost when players are marked paid', async () => {
    const updateCost = vi.fn(async () => success<void>(undefined));
    render(
      <MatchCostPanel
        match={pricedMatch()}
        organiser
        updateCost={updateCost}
        setPaymentStatus={vi.fn()}
        onSettled={vi.fn()}
      />,
    );

    await userEvent.click(screen.getByRole('button', { name: EDIT_COST_LABEL }));
    const costInput = screen.getByLabelText('Total match cost');
    await userEvent.clear(costInput);

    expect(screen.getByText(clearCostWarning(1))).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: SAVE_COST_LABEL }));
    await waitFor(() => {
      expect(updateCost).toHaveBeenCalledWith(
        { totalCost: null, currency: 'GBP', paymentNotes: null },
        expect.any(AbortSignal),
      );
    });
  });
});

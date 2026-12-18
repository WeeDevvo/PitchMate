/**
 * Match cost transparency and manual payment tracking panel.
 *
 * - Free match: hidden for plain members; organisers see a quiet button to add a cost (unless cancelled).
 * - Priced match (all active members): total cost, server-calculated per-player share, plain-text
 *   payment notes (never clickable links/triggers), and the caller's own Paid / Unpaid badge if playing.
 * - Priced match (organisers only): Edit cost action, collected vs. outstanding summary with progress
 *   bar, and an accessible per-participant Paid / Unpaid switch checklist with single-flight protection
 *   and polite live-region announcements.
 */
import { useId, useState, type ReactElement } from 'react';

import { LiveRegion } from '../../auth';
import { Badge, Banner, Button, GuestBadge, Icon, PlayerRow } from '../../../ui';
import type { CallResult, UpdateMatchCostCommand } from '../api/matchesApi';
import { formatMoney, paymentTrackingActiveForState } from '../lib/matchCost';
import {
  ADD_COST_LABEL,
  COST_CHECKLIST_EMPTY_HINT,
  COST_CHECKLIST_HEADING,
  COST_CHECKLIST_HINT,
  COST_PAID_LABEL,
  COST_PER_PLAYER_LABEL,
  COST_SHARE_PENDING_STATEMENT,
  COST_TOTAL_LABEL,
  COST_UNPAID_LABEL,
  COST_YOUR_STATUS_LABEL,
  EDIT_COST_LABEL,
  GENERIC_MATCHES_FAILURE,
  MATCH_COST_HEADING,
  REJECTION_MESSAGES,
  paymentAnnouncement,
  paymentProgressLabel,
  paymentSummaryText,
  paymentToggleLabel,
  perPlayerShareCaption,
} from '../lib/messages';
import type { MatchDetail, Participant } from '../lib/parse/matchDetail';
import { EditMatchCostDialog } from './EditMatchCostDialog';

export interface MatchCostPanelProps {
  readonly match: MatchDetail;
  readonly organiser: boolean;
  readonly updateCost: (command: UpdateMatchCostCommand, signal: AbortSignal) => Promise<CallResult<void>>;
  readonly setPaymentStatus: (
    membershipId: string,
    isPaid: boolean,
    signal: AbortSignal,
  ) => Promise<CallResult<void>>;
  readonly onSettled: () => void;
}

export function MatchCostPanel({
  match,
  organiser,
  updateCost,
  setPaymentStatus,
  onSettled,
}: MatchCostPanelProps): ReactElement | null {
  const headingId = `${useId()}-heading`;
  const checklistHeadingId = `${useId()}-checklist`;
  const liveRegionId = `${useId()}-announcement`;

  const [editing, setEditing] = useState(false);
  const [pendingIds, setPendingIds] = useState<ReadonlySet<string>>(() => new Set());
  const [announcement, setAnnouncement] = useState<string | null>(null);
  const [toggleError, setToggleError] = useState<string | null>(null);

  const canEdit = organiser && match.state !== 'Cancelled';
  if (match.cost === null && !canEdit) {
    return null;
  }

  const togglePayment = async (participant: Participant): Promise<void> => {
    if (pendingIds.has(participant.membershipId)) return;

    const nextPaid = !(participant.isPaid ?? false);
    setToggleError(null);
    setPendingIds((current) => new Set(current).add(participant.membershipId));

    const controller = new AbortController();
    const result = await setPaymentStatus(participant.membershipId, nextPaid, controller.signal);

    setPendingIds((current) => {
      const next = new Set(current);
      next.delete(participant.membershipId);
      return next;
    });

    if (result.kind === 'success') {
      setAnnouncement(paymentAnnouncement(participant.displayName, nextPaid));
      onSettled();
    } else {
      const message =
        result.kind === 'rejected' ? REJECTION_MESSAGES[result.reason] : GENERIC_MATCHES_FAILURE;
      setToggleError(message);
    }
  };

  if (match.cost === null) {
    return (
      <section className="matches-panel matches-cost-empty" aria-labelledby={headingId}>
        <div className="matches-panel__head">
          <h2 id={headingId} className="matches-subheading">
            {MATCH_COST_HEADING}
          </h2>
          <Button type="button" variant="secondary" size="sm" icon="plus" onClick={() => setEditing(true)}>
            {ADD_COST_LABEL}
          </Button>
        </div>
        {editing ? (
          <EditMatchCostDialog
            open={editing}
            currentCost={null}
            paidCount={0}
            save={updateCost}
            onClose={() => setEditing(false)}
            onSettled={onSettled}
          />
        ) : null}
      </section>
    );
  }

  const { cost, paymentSummary } = match;
  const totalFormatted = formatMoney(cost.totalCost, cost.currency);
  const shareFormatted =
    cost.perPlayerShare === null ? null : formatMoney(cost.perPlayerShare, cost.currency);
  const showChecklist =
    organiser && paymentSummary !== null && paymentTrackingActiveForState(match.state) && match.participants.length > 0;
  const progressPercent =
    paymentSummary === null || match.participantCount === 0
      ? 0
      : Math.round((paymentSummary.paidCount / match.participantCount) * 100);

  return (
    <section className="matches-panel matches-cost" aria-labelledby={headingId}>
      <div className="matches-panel__head">
        <h2 id={headingId} className="matches-subheading">
          {MATCH_COST_HEADING}
        </h2>
        {canEdit ? (
          <Button type="button" variant="ghost" size="sm" icon="edit" onClick={() => setEditing(true)}>
            {EDIT_COST_LABEL}
          </Button>
        ) : null}
      </div>

      <dl className="matches-facts matches-cost__facts">
        <div>
          <dt>{COST_TOTAL_LABEL}</dt>
          <dd className="pm-num">{totalFormatted}</dd>
        </div>
        <div>
          <dt>{COST_PER_PLAYER_LABEL}</dt>
          <dd className="pm-num">
            {shareFormatted === null
              ? COST_SHARE_PENDING_STATEMENT
              : `${shareFormatted} · ${perPlayerShareCaption(match.participantCount)}`}
          </dd>
        </div>
        {match.callerIsParticipant && match.callerIsPaid !== null ? (
          <div>
            <dt>{COST_YOUR_STATUS_LABEL}</dt>
            <dd>
              <Badge
                tone={match.callerIsPaid ? 'paid' : 'unpaid'}
                icon={match.callerIsPaid ? 'check' : 'clock'}
              >
                {match.callerIsPaid ? COST_PAID_LABEL : COST_UNPAID_LABEL}
              </Badge>
            </dd>
          </div>
        ) : null}
      </dl>

      {cost.paymentNotes === null ? null : (
        <p className="matches-cost__notes">{cost.paymentNotes}</p>
      )}

      {organiser && paymentSummary !== null ? (
        <div className="matches-cost__admin">
          <div className="matches-cost__summary">
            <p className="matches-cost__summary-text pm-num">
              {paymentSummaryText(
                formatMoney(paymentSummary.collectedAmount, cost.currency),
                totalFormatted,
                paymentSummary.unpaidCount,
                match.participantCount,
              )}
            </p>
            {match.participantCount > 0 ? (
              <div
                className="matches-cost__progress"
                role="progressbar"
                aria-label={paymentProgressLabel(paymentSummary.paidCount, match.participantCount)}
                aria-valuemin={0}
                aria-valuemax={match.participantCount}
                aria-valuenow={paymentSummary.paidCount}
              >
                <div className="matches-cost__progress-fill" style={{ width: `${progressPercent}%` }} />
              </div>
            ) : null}
          </div>

          {showChecklist ? (
            <div className="matches-cost__checklist">
              <div className="matches-panel__head">
                <h3 id={checklistHeadingId} className="matches-minor-heading">
                  {COST_CHECKLIST_HEADING}
                </h3>
              </div>
              <p className="matches-hint">{COST_CHECKLIST_HINT}</p>
              <ul className="matches-roster" aria-labelledby={checklistHeadingId}>
                {[...match.participants]
                  .sort((a, b) => a.rosterPosition - b.rosterPosition)
                  .map((participant) => {
                    const isPaid = participant.isPaid ?? false;
                    const pending = pendingIds.has(participant.membershipId);
                    return (
                      <li key={participant.membershipId}>
                        <PlayerRow
                          name={participant.displayName}
                          guest={participant.isGuest}
                          badges={participant.isGuest ? <GuestBadge /> : undefined}
                          end={
                            <button
                              type="button"
                              role="switch"
                              className="matches-payment-switch"
                              aria-checked={isPaid}
                              aria-label={paymentToggleLabel(participant.displayName, isPaid)}
                              aria-disabled={pending ? true : undefined}
                              aria-busy={pending ? true : undefined}
                              onClick={() => void togglePayment(participant)}
                            >
                              <Icon name={isPaid ? 'check' : 'clock'} size={14} strokeWidth={2.5} />
                              <span>{isPaid ? COST_PAID_LABEL : COST_UNPAID_LABEL}</span>
                            </button>
                          }
                        />
                      </li>
                    );
                  })}
              </ul>
              {toggleError === null ? null : <Banner tone="error">{toggleError}</Banner>}
            </div>
          ) : (
            <p className="matches-hint">{COST_CHECKLIST_EMPTY_HINT}</p>
          )}
        </div>
      ) : null}

      <LiveRegion id={liveRegionId} message={announcement} />

      {editing ? (
        <EditMatchCostDialog
          open={editing}
          currentCost={cost}
          paidCount={paymentSummary?.paidCount ?? 0}
          save={updateCost}
          onClose={() => setEditing(false)}
          onSettled={onSettled}
        />
      ) : null}
    </section>
  );
}

export default MatchCostPanel;

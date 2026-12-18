/**
 * Dialog for organisers to add, update, or clear a match's optional pitch cost
 * and plain-text payment notes. Clearing a priced match that already has paid
 * participants displays a clear warning that all paid statuses will reset.
 */
import { useId, useState, type FormEvent, type ReactElement } from 'react';

import { Banner, Button, Dialog, Select, TextField } from '../../../ui';
import type { CallResult, UpdateMatchCostCommand } from '../api/matchesApi';
import {
  CURRENCY_OPTIONS,
  DEFAULT_CURRENCY,
  PAYMENT_NOTES_MAX_LENGTH,
  parseCostInput,
  validatePaymentNotes,
  type CostInputProblem,
} from '../lib/matchCost';
import {
  CANCEL_LABEL,
  COST_CLEAR_RESET_TITLE,
  COST_PROBLEM_MESSAGES,
  EDIT_COST_DIALOG_TITLE,
  GENERIC_MATCHES_FAILURE,
  MATCH_COST_CURRENCY_LABEL,
  MATCH_COST_FREE_HINT,
  MATCH_COST_LABEL,
  PAYMENT_NOTES_HINT,
  PAYMENT_NOTES_LABEL,
  REJECTION_MESSAGES,
  SAVE_COST_LABEL,
  SAVING_COST_LABEL,
  clearCostWarning,
} from '../lib/messages';
import type { MatchCost } from '../lib/parse/matchDetail';
import type { CurrencyCode } from '../lib/wireEnums';
import { useAction } from '../state/useAction';

export interface EditMatchCostDialogProps {
  readonly open: boolean;
  readonly currentCost: MatchCost | null;
  readonly paidCount: number;
  readonly save: (command: UpdateMatchCostCommand, signal: AbortSignal) => Promise<CallResult<void>>;
  readonly onClose: () => void;
  readonly onSettled: () => void;
}

export function EditMatchCostDialog({
  open,
  currentCost,
  paidCount,
  save,
  onClose,
  onSettled,
}: EditMatchCostDialogProps): ReactElement {
  const formId = `${useId()}-form`;
  const [costText, setCostText] = useState(
    currentCost === null ? '' : currentCost.totalCost.toFixed(2),
  );
  const [currency, setCurrency] = useState<CurrencyCode>(
    currentCost?.currency ?? DEFAULT_CURRENCY,
  );
  const [notes, setNotes] = useState(currentCost?.paymentNotes ?? '');
  const [costProblem, setCostProblem] = useState<CostInputProblem | null>(null);
  const [notesProblem, setNotesProblem] = useState<CostInputProblem | null>(null);
  const action = useAction<void>();

  const parsedPreview = parseCostInput(costText);
  const willClearPaidPlayers =
    currentCost !== null && paidCount > 0 && parsedPreview.ok && parsedPreview.value === null;
  const showNotesField = parsedPreview.ok && parsedPreview.value !== null;

  const handleSubmit = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    if (action.busy) return;

    const costParsed = parseCostInput(costText);
    if (!costParsed.ok) {
      setCostProblem(costParsed.problem);
      return;
    }

    const notesParsed = costParsed.value === null ? { ok: true as const, value: null } : validatePaymentNotes(notes);
    if (!notesParsed.ok) {
      setCostProblem(null);
      setNotesProblem(notesParsed.problem);
      return;
    }

    setCostProblem(null);
    setNotesProblem(null);

    const outcome = await action.run((signal) =>
      save(
        {
          totalCost: costParsed.value,
          currency: costParsed.value === null ? DEFAULT_CURRENCY : currency,
          paymentNotes: notesParsed.value,
        },
        signal,
      ),
    );

    if (outcome !== null && outcome.kind === 'success') {
      onSettled();
      onClose();
    }
  };

  const failure =
    action.outcome === null || action.outcome.kind === 'success'
      ? null
      : action.outcome.kind === 'rejected'
        ? REJECTION_MESSAGES[action.outcome.reason]
        : GENERIC_MATCHES_FAILURE;

  return (
    <Dialog
      open={open}
      title={EDIT_COST_DIALOG_TITLE}
      onClose={onClose}
      actions={
        <>
          <Button type="button" variant="ghost" onClick={onClose}>
            {CANCEL_LABEL}
          </Button>
          <Button
            type="submit"
            form={formId}
            loading={action.busy}
            aria-disabled={action.busy ? true : undefined}
          >
            {action.busy ? SAVING_COST_LABEL : SAVE_COST_LABEL}
          </Button>
        </>
      }
    >
      <form id={formId} className="matches-cost-form" noValidate onSubmit={(event) => void handleSubmit(event)}>
        <div className="matches-cost-row">
          <TextField
            label={MATCH_COST_LABEL}
            hint={MATCH_COST_FREE_HINT}
            inputMode="decimal"
            autoComplete="off"
            placeholder="0.00"
            value={costText}
            error={costProblem === null ? null : COST_PROBLEM_MESSAGES[costProblem]}
            onChange={(event) => setCostText(event.target.value)}
          />
          <Select
            label={MATCH_COST_CURRENCY_LABEL}
            options={CURRENCY_OPTIONS}
            value={currency}
            onChange={(event) => setCurrency(event.target.value as CurrencyCode)}
          />
        </div>

        {showNotesField ? (
          <TextField
            label={PAYMENT_NOTES_LABEL}
            hint={PAYMENT_NOTES_HINT}
            autoComplete="off"
            maxLength={PAYMENT_NOTES_MAX_LENGTH}
            value={notes}
            error={notesProblem === null ? null : COST_PROBLEM_MESSAGES[notesProblem]}
            onChange={(event) => setNotes(event.target.value)}
          />
        ) : null}

        {willClearPaidPlayers ? (
          <Banner tone="warn" title={COST_CLEAR_RESET_TITLE}>
            {clearCostWarning(paidCount)}
          </Banner>
        ) : null}

        {failure === null ? null : <Banner tone="error">{failure}</Banner>}
      </form>
    </Dialog>
  );
}

export default EditMatchCostDialog;

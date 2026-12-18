using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using PitchMate.Domain.Matches;

namespace PitchMate.Domain.Tests.Matches;

/// <summary>
/// Property-based tests verifying rounding and reconciliation invariants for <see cref="MatchCostSummary.Compute"/>.
/// </summary>
public class MatchCostSummaryPropertyTests
{
    [Property(MaxTest = 200)]
    public Property ReconciliationInvariantsAlwaysHold() =>
        Prop.ForAll(
            Arb.From(
                from pence in Gen.Choose(1, 1_000_000)
                from participants in Gen.Choose(0, 30)
                from paidRatio in Gen.Choose(0, participants)
                select (Total: pence / 100m, Participants: participants, Paid: paidRatio)),
            input =>
            {
                MatchCostSummary summary = MatchCostSummary.Compute(
                    input.Total,
                    CurrencyCode.GBP,
                    paymentNotes: null,
                    input.Participants,
                    input.Paid);

                bool boundsHold = summary.CollectedAmount >= 0m
                    && summary.CollectedAmount <= input.Total
                    && summary.OutstandingAmount >= 0m
                    && summary.OutstandingAmount <= input.Total
                    && summary.CollectedAmount + summary.OutstandingAmount == input.Total;

                bool countsHold = summary.PaidCount == input.Paid
                    && summary.PaidCount + summary.UnpaidCount == input.Participants;

                bool zeroParticipantsHold = input.Participants != 0
                    || (summary.PerPlayerShare is null && summary.CollectedAmount == 0m && summary.OutstandingAmount == input.Total);

                bool allPaidHolds = input.Participants == 0
                    || input.Paid != input.Participants
                    || (summary.CollectedAmount == input.Total && summary.OutstandingAmount == 0m);

                bool sharePrecisionHolds = summary.PerPlayerShare is null
                    || decimal.Round(summary.PerPlayerShare.Value, 2) == summary.PerPlayerShare.Value;

                return (boundsHold && countsHold && zeroParticipantsHold && allPaidHolds && sharePrecisionHolds)
                    .ToProperty()
                    .Label($"Total={input.Total}, N={input.Participants}, Paid={input.Paid} => {summary}");
            });
}

namespace PitchMate.Domain.Matches;

/// <summary>
/// Server-calculated cost split and manual reconciliation summary for a priced match.
/// Enforces consistent rounding and clamping so collected plus outstanding always equals
/// <see cref="TotalCost"/> and marking every participant paid reconciles cleanly to zero outstanding.
/// </summary>
/// <param name="TotalCost">The total pitch fee configured for the match.</param>
/// <param name="Currency">The currency code for all monetary amounts.</param>
/// <param name="PerPlayerShare">The rounded share per participant, or <see langword="null"/> when no participants are confirmed yet.</param>
/// <param name="PaymentNotes">Optional plain-text organiser payment notes.</param>
/// <param name="CollectedAmount">The clamped amount considered collected from paid participants.</param>
/// <param name="OutstandingAmount">The remaining balance (<c>TotalCost - CollectedAmount</c>).</param>
/// <param name="PaidCount">The number of participants marked paid.</param>
/// <param name="UnpaidCount">The number of participants still marked unpaid.</param>
public sealed record MatchCostSummary(
    decimal TotalCost,
    CurrencyCode Currency,
    decimal? PerPlayerShare,
    string? PaymentNotes,
    decimal CollectedAmount,
    decimal OutstandingAmount,
    int PaidCount,
    int UnpaidCount)
{
    /// <summary>
    /// Computes the dynamic per-player share and reconciliation totals for a match.
    /// </summary>
    /// <param name="totalCost">Total configured cost (must be strictly positive).</param>
    /// <param name="currency">Currency of <paramref name="totalCost"/>.</param>
    /// <param name="paymentNotes">Optional plain-text notes.</param>
    /// <param name="participantCount">Total number of playing participants (guests included).</param>
    /// <param name="paidCount">Number of participants currently marked paid.</param>
    public static MatchCostSummary Compute(
        decimal totalCost,
        CurrencyCode currency,
        string? paymentNotes,
        int participantCount,
        int paidCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(totalCost);
        ArgumentOutOfRangeException.ThrowIfNegative(participantCount);
        ArgumentOutOfRangeException.ThrowIfNegative(paidCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(paidCount, participantCount);

        if (participantCount == 0)
        {
            return new MatchCostSummary(
                totalCost,
                currency,
                PerPlayerShare: null,
                paymentNotes,
                CollectedAmount: 0m,
                OutstandingAmount: totalCost,
                PaidCount: 0,
                UnpaidCount: 0);
        }

        decimal perPlayerShare = Math.Round(totalCost / participantCount, 2, MidpointRounding.AwayFromZero);
        int unpaidCount = participantCount - paidCount;

        decimal collectedAmount = paidCount == participantCount
            ? totalCost
            : Math.Min(totalCost, paidCount * perPlayerShare);
        decimal outstandingAmount = totalCost - collectedAmount;

        return new MatchCostSummary(
            totalCost,
            currency,
            perPlayerShare,
            paymentNotes,
            collectedAmount,
            outstandingAmount,
            paidCount,
            unpaidCount);
    }
}

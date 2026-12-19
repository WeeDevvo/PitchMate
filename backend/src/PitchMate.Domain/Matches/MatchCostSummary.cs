namespace PitchMate.Domain.Matches;

/// <summary>
/// Server-calculated cost split and manual reconciliation summary for a priced match.
/// Enforces consistent rounding and clamping so collected plus outstanding always equals
/// <see cref="TotalCost"/> and marking every participant paid reconciles cleanly to zero outstanding.
/// </summary>
/// <param name="TotalCost">The total pitch fee configured for the match.</param>
/// <param name="Currency">The currency code for all monetary amounts.</param>
/// <param name="PerPlayerShare">The rounded share per participant, or <see langword="null"/> when no participants are confirmed yet.</param>
/// <param name="CollectedAmount">The clamped amount considered collected from paid participants.</param>
/// <param name="OutstandingAmount">The remaining balance (<c>TotalCost - CollectedAmount</c>).</param>
/// <param name="PaidCount">The number of participants marked paid.</param>
/// <param name="UnpaidCount">The number of participants still marked unpaid.</param>
public sealed record MatchCostSummary(
    decimal TotalCost,
    CurrencyCode Currency,
    decimal? PerPlayerShare,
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
    /// <param name="participantCount">Total number of playing participants (guests included).</param>
    /// <param name="paidCount">Number of participants currently marked paid.</param>
    public static MatchCostSummary Compute(
        decimal totalCost,
        CurrencyCode currency,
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
            collectedAmount,
            outstandingAmount,
            paidCount,
            unpaidCount);
    }
}

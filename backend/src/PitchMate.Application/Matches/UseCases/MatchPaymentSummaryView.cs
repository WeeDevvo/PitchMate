namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// Organiser-only payment reconciliation summary returned on <see cref="MatchDetail"/> when a match
/// carries a cost. Always <see langword="null"/> for non-organisers and free matches.
/// </summary>
/// <param name="CollectedAmount">Clamped amount considered collected from paid participants.</param>
/// <param name="OutstandingAmount">Remaining balance (<c>TotalCost - CollectedAmount</c>).</param>
/// <param name="PaidCount">Number of participants marked paid.</param>
/// <param name="UnpaidCount">Number of participants still marked unpaid.</param>
public sealed record MatchPaymentSummaryView(
    decimal CollectedAmount,
    decimal OutstandingAmount,
    int PaidCount,
    int UnpaidCount);

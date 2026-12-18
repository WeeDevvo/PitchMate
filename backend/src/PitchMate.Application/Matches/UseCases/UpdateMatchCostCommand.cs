using PitchMate.Domain.Matches;

namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// A request by an organiser to set, update, or clear the optional cost configuration of a match.
/// </summary>
/// <param name="ActingUserId">The authenticated user resolved from the access token.</param>
/// <param name="MatchId">The target match identity.</param>
/// <param name="TotalCost">The new total cost, or <see langword="null"/> / <c>0</c> to clear cost and mark free.</param>
/// <param name="Currency">The currency code (defaults to <see cref="CurrencyCode.GBP"/> when omitted).</param>
/// <param name="PaymentNotes">Optional plain-text payment instructions (cleared when free).</param>
public sealed record UpdateMatchCostCommand(
    Guid ActingUserId,
    Guid MatchId,
    decimal? TotalCost,
    CurrencyCode? Currency,
    string? PaymentNotes);

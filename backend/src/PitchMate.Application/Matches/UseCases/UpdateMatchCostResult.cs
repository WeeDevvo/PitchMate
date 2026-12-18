using PitchMate.Domain.Matches;

namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// The persisted cost configuration returned after an organiser updates or clears a match's cost.
/// </summary>
public sealed record UpdateMatchCostResult(
    Guid MatchId,
    decimal? TotalCost,
    CurrencyCode Currency,
    string? PaymentNotes);

using PitchMate.Domain.Matches;

namespace PitchMate.Api.Matches.Endpoints;

/// <summary>
/// Request body for updating or clearing a match's optional cost configuration.
/// Supplying <see langword="null"/> or <c>0</c> for <paramref name="TotalCost"/> marks the match free
/// and clears payment notes and participant paid statuses.
/// </summary>
public sealed record UpdateMatchCostRequest(
    decimal? TotalCost,
    CurrencyCode? Currency,
    string? PaymentNotes);

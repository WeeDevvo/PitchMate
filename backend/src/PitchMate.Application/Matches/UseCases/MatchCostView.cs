using PitchMate.Domain.Matches;

namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// Public (squad-member visible) match cost breakdown returned on <see cref="MatchDetail"/> when a
/// match carries a pitch fee.
/// </summary>
/// <param name="TotalCost">Total configured match cost.</param>
/// <param name="Currency">Currency code for all amounts.</param>
/// <param name="PerPlayerShare">Server-calculated per-player share, or <see langword="null"/> when no participants are confirmed yet.</param>
/// <param name="PaymentNotes">Optional plain-text payment instructions supplied by the organiser.</param>
public sealed record MatchCostView(
    decimal TotalCost,
    CurrencyCode Currency,
    decimal? PerPlayerShare,
    string? PaymentNotes);

namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// The persisted payment status returned after an organiser marks a participant paid or unpaid.
/// </summary>
public sealed record SetParticipantPaymentStatusResult(
    Guid MatchId,
    Guid SquadMembershipId,
    bool IsPaid,
    DateTimeOffset? PaidAt);

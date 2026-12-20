namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// A request by an organiser to manually mark a match participant as paid or unpaid.
/// </summary>
/// <param name="ActingUserId">The authenticated user resolved from the access token.</param>
/// <param name="MatchId">The target match identity.</param>
/// <param name="MembershipId">The participating squad membership identity.</param>
/// <param name="IsPaid"><see langword="true"/> to mark paid; <see langword="false"/> to mark unpaid.</param>
public sealed record SetParticipantPaymentStatusCommand(
    Guid ActingUserId,
    Guid MatchId,
    Guid MembershipId,
    bool IsPaid);

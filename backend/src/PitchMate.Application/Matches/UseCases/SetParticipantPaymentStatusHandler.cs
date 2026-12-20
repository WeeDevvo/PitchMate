using PitchMate.Application.Common.Persistence;
using PitchMate.Application.Matches.Abstractions;
using PitchMate.Application.Squads.Abstractions;
using PitchMate.Domain.Matches;
using SquadMembership = PitchMate.Domain.Squads.SquadMembership;

namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// Manually toggles a match participant between paid and unpaid. Only an active owner or admin of
/// the owning squad may perform this action, and squads inside their deletion grace period are
/// rejected with the same uniform authorisation failure.
/// </summary>
public sealed class SetParticipantPaymentStatusHandler
{
    private readonly IMatchRepository _matches;
    private readonly ISquadMembershipRepository _memberships;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;

    /// <summary>Creates the handler over the match and membership repositories, unit of work, and clock.</summary>
    public SetParticipantPaymentStatusHandler(
        IMatchRepository matches,
        ISquadMembershipRepository memberships,
        IUnitOfWork unitOfWork,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(memberships);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(clock);

        _matches = matches;
        _memberships = memberships;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    /// <summary>Handles a <see cref="SetParticipantPaymentStatusCommand"/> atomically.</summary>
    public async Task<Result<SetParticipantPaymentStatusResult>> HandleAsync(
        SetParticipantPaymentStatusCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.ActingUserId == Guid.Empty)
        {
            return Result<SetParticipantPaymentStatusResult>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed, "An acting user identifier is required."));
        }

        if (command.MatchId == Guid.Empty)
        {
            return Result<SetParticipantPaymentStatusResult>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed, "A match identifier is required."));
        }

        if (command.MembershipId == Guid.Empty)
        {
            return Result<SetParticipantPaymentStatusResult>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed, "A membership identifier is required."));
        }

        Match? match = await _matches.GetByIdAsync(command.MatchId, cancellationToken);
        if (match is null || await _memberships.IsSquadPendingDeletionAsync(match.SquadId, cancellationToken))
        {
            return Result<SetParticipantPaymentStatusResult>.Fail(MatchAuthorization.RequireOrganiser(null).Error!);
        }

        SquadMembership? acting =
            await _memberships.GetByUserAndSquadAsync(command.ActingUserId, match.SquadId, cancellationToken);
        Result gate = MatchAuthorization.RequireOrganiser(acting);
        if (!gate.IsSuccess)
        {
            return Result<SetParticipantPaymentStatusResult>.Fail(gate.Error!);
        }

        Result updated = match.SetParticipantPaymentStatus(command.MembershipId, command.IsPaid, _clock.GetUtcNow());
        if (!updated.IsSuccess)
        {
            return Result<SetParticipantPaymentStatusResult>.Fail(updated.Error!);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        MatchParticipant participant = match.Participants.Single(p => p.SquadMembershipId == command.MembershipId);
        return Result<SetParticipantPaymentStatusResult>.Ok(new SetParticipantPaymentStatusResult(
            match.Id,
            participant.SquadMembershipId,
            participant.IsPaid,
            participant.PaidAt));
    }
}

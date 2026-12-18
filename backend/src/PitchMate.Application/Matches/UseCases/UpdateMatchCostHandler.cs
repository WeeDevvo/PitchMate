using PitchMate.Application.Common.Persistence;
using PitchMate.Application.Matches.Abstractions;
using PitchMate.Application.Squads.Abstractions;
using PitchMate.Domain.Matches;
using SquadMembership = PitchMate.Domain.Squads.SquadMembership;

namespace PitchMate.Application.Matches.UseCases;

/// <summary>
/// Updates or clears the optional cost configuration on a match. Only an active owner or admin of
/// the owning squad may perform this action, and squads inside their deletion grace period are
/// rejected with the same uniform authorisation failure.
/// </summary>
public sealed class UpdateMatchCostHandler
{
    private readonly IMatchRepository _matches;
    private readonly ISquadMembershipRepository _memberships;
    private readonly IUnitOfWork _unitOfWork;

    /// <summary>Creates the handler over the match and membership repositories and unit of work.</summary>
    public UpdateMatchCostHandler(
        IMatchRepository matches,
        ISquadMembershipRepository memberships,
        IUnitOfWork unitOfWork)
    {
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(memberships);
        ArgumentNullException.ThrowIfNull(unitOfWork);

        _matches = matches;
        _memberships = memberships;
        _unitOfWork = unitOfWork;
    }

    /// <summary>Handles an <see cref="UpdateMatchCostCommand"/> atomically.</summary>
    public async Task<Result<UpdateMatchCostResult>> HandleAsync(
        UpdateMatchCostCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.ActingUserId == Guid.Empty)
        {
            return Result<UpdateMatchCostResult>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed, "An acting user identifier is required."));
        }

        if (command.MatchId == Guid.Empty)
        {
            return Result<UpdateMatchCostResult>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed, "A match identifier is required."));
        }

        Match? match = await _matches.GetByIdAsync(command.MatchId, cancellationToken);
        if (match is null || await _memberships.IsSquadPendingDeletionAsync(match.SquadId, cancellationToken))
        {
            return Result<UpdateMatchCostResult>.Fail(MatchAuthorization.RequireOrganiser(null).Error!);
        }

        SquadMembership? acting =
            await _memberships.GetByUserAndSquadAsync(command.ActingUserId, match.SquadId, cancellationToken);
        Result gate = MatchAuthorization.RequireOrganiser(acting);
        if (!gate.IsSuccess)
        {
            return Result<UpdateMatchCostResult>.Fail(gate.Error!);
        }

        Result updated = match.UpdateCost(command.TotalCost, command.Currency, command.PaymentNotes);
        if (!updated.IsSuccess)
        {
            return Result<UpdateMatchCostResult>.Fail(updated.Error!);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<UpdateMatchCostResult>.Ok(new UpdateMatchCostResult(
            match.Id,
            match.TotalCost,
            match.Currency,
            match.PaymentNotes));
    }
}

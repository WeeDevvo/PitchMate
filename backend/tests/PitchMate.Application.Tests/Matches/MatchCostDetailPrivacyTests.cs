using PitchMate.Application.Matches.Abstractions;
using PitchMate.Application.Matches.UseCases;
using PitchMate.Application.Squads.Abstractions;
using PitchMate.Domain.Matches;
using PitchMate.Domain.Squads;

namespace PitchMate.Application.Tests.Matches;

/// <summary>
/// Verifies organiser vs. member privacy masking for match cost and payment status inside
/// <see cref="GetMatchDetailHandler"/>.
/// </summary>
public sealed class MatchCostDetailPrivacyTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PaidAt = Now.AddHours(3);

    [Fact]
    public async Task Organiser_SeesFullCostSummaryAndAllParticipantPaymentStatuses()
    {
        Guid squadId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();
        SquadMembership owner = SquadMembership.CreateOwner(squadId, userId, "Owner").Value!;
        Guid otherId = Guid.NewGuid();

        MatchDetailProjection projection = BuildProjection(squadId, owner.Id, otherId, totalCost: 60m);
        GetMatchDetailHandler handler = BuildHandler(projection, owner);

        var result = await handler.HandleAsync(new GetMatchDetailCommand(userId, projection.MatchId), CancellationToken.None);

        Assert.True(result.IsSuccess);
        MatchDetail detail = result.Value!;
        Assert.NotNull(detail.Cost);
        Assert.Equal(60m, detail.Cost!.TotalCost);
        Assert.Equal(30m, detail.Cost.PerPlayerShare);
        Assert.Equal("Monzo ref", detail.Cost.PaymentNotes);

        Assert.NotNull(detail.PaymentSummary);
        Assert.Equal(30m, detail.PaymentSummary!.CollectedAmount);
        Assert.Equal(30m, detail.PaymentSummary.OutstandingAmount);
        Assert.Equal(1, detail.PaymentSummary.PaidCount);
        Assert.Equal(1, detail.PaymentSummary.UnpaidCount);

        Assert.True(detail.CallerIsPaid);
        Assert.Equal(PaidAt, detail.CallerPaidAt);
        Assert.True(detail.Participants[0].IsPaid);
        Assert.Equal(PaidAt, detail.Participants[0].PaidAt);
        Assert.False(detail.Participants[1].IsPaid);
        Assert.Null(detail.Participants[1].PaidAt);
    }

    [Fact]
    public async Task PlainMember_SeesCostAndOwnStatusOnly_NeverOtherPlayersOrSummary()
    {
        Guid squadId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();
        SquadMembership member = SquadMembership.CreateRegistered(squadId, userId, "Member").Value!;
        Guid otherId = Guid.NewGuid();

        MatchDetailProjection projection = BuildProjection(squadId, otherId, member.Id, totalCost: 60m);
        GetMatchDetailHandler handler = BuildHandler(projection, member);

        var result = await handler.HandleAsync(new GetMatchDetailCommand(userId, projection.MatchId), CancellationToken.None);

        Assert.True(result.IsSuccess);
        MatchDetail detail = result.Value!;
        Assert.NotNull(detail.Cost);
        Assert.Equal(30m, detail.Cost!.PerPlayerShare);
        Assert.Null(detail.PaymentSummary);
        Assert.False(detail.CallerIsPaid);
        Assert.Null(detail.CallerPaidAt);
        Assert.All(detail.Participants, p =>
        {
            Assert.Null(p.IsPaid);
            Assert.Null(p.PaidAt);
        });
    }

    [Fact]
    public async Task FreeMatch_ReturnsNullCostAndPaymentFieldsEvenForOrganiser()
    {
        Guid squadId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();
        SquadMembership owner = SquadMembership.CreateOwner(squadId, userId, "Owner").Value!;

        MatchDetailProjection projection = BuildProjection(squadId, owner.Id, Guid.NewGuid(), totalCost: null);
        GetMatchDetailHandler handler = BuildHandler(projection, owner);

        var result = await handler.HandleAsync(new GetMatchDetailCommand(userId, projection.MatchId), CancellationToken.None);

        Assert.True(result.IsSuccess);
        MatchDetail detail = result.Value!;
        Assert.Null(detail.Cost);
        Assert.Null(detail.PaymentSummary);
        Assert.Null(detail.CallerIsPaid);
        Assert.Null(detail.CallerPaidAt);
        Assert.All(detail.Participants, p =>
        {
            Assert.Null(p.IsPaid);
            Assert.Null(p.PaidAt);
        });
    }

    private static MatchDetailProjection BuildProjection(Guid squadId, Guid paidMemberId, Guid unpaidMemberId, decimal? totalCost) =>
        new(
            MatchId: Guid.CreateVersion7(),
            SquadId: squadId,
            State: MatchState.Completed,
            Location: "Powerleague",
            CandidateDays: [Now.AddDays(1)],
            ConfirmedDay: Now.AddDays(1),
            Participants:
            [
                new ParticipantView(paidMemberId, "Paid Player", IsGuest: false, RosterPosition: 0, IsPaid: totalCost is not null, PaidAt: totalCost is not null ? PaidAt : null),
                new ParticipantView(unpaidMemberId, "Unpaid Player", IsGuest: false, RosterPosition: 1, IsPaid: totalCost is not null ? false : null, PaidAt: null),
            ],
            RecordedResult: null,
            StartedAt: Now.AddDays(1),
            CompletedAt: Now.AddDays(1).AddHours(1),
            TotalCost: totalCost,
            Currency: CurrencyCode.GBP,
            PaymentNotes: totalCost is not null ? "Monzo ref" : null);

    private static GetMatchDetailHandler BuildHandler(MatchDetailProjection projection, SquadMembership acting) =>
        new(
            new FixedSource(projection),
            new FixedMemberships(acting),
            new EmptyAvailability());

    private sealed class FixedSource(MatchDetailProjection projection) : IMatchDetailSource
    {
        public Task<MatchDetailProjection?> FindAsync(Guid matchId, CancellationToken cancellationToken) =>
            Task.FromResult<MatchDetailProjection?>(projection);
    }

    private sealed class EmptyAvailability : IAvailabilityRepository
    {
        public Task<AvailabilityResponse?> GetResponseAsync(Guid matchId, Guid squadMembershipId, CancellationToken cancellationToken) =>
            Task.FromResult<AvailabilityResponse?>(null);
        public Task<IReadOnlyList<AvailabilityResponse>> ListResponsesAsync(Guid matchId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AvailabilityResponse>>([]);
        public Task UpsertAsync(AvailabilityResponse response, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RemoveAsync(AvailabilityResponse response, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FixedMemberships(SquadMembership acting) : ISquadMembershipRepository
    {
        public Task<SquadMembership?> GetByUserAndSquadAsync(Guid userId, Guid squadId, CancellationToken cancellationToken) =>
            Task.FromResult(userId == acting.UserId && squadId == acting.SquadId ? acting : null);
        public Task<bool> IsSquadPendingDeletionAsync(Guid squadId, CancellationToken cancellationToken) => Task.FromResult(false);
        public Task AddAsync(SquadMembership membership, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SquadMembership?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<SquadMembership>> ListForSquadAsync(Guid squadId, bool activeOnly, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<SquadMembership>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> DisplayNameTakenAsync(Guid squadId, string normalisedName, Guid? excludingMembershipId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SquadMembership?> GetOwnerAsync(Guid squadId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void RemovePermanently(SquadMembership membership) => throw new NotSupportedException();
    }
}

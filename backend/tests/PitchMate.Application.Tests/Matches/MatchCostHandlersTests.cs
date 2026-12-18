using PitchMate.Application.Common.Persistence;
using PitchMate.Application.Matches.Abstractions;
using PitchMate.Application.Matches.UseCases;
using PitchMate.Application.Squads.Abstractions;
using PitchMate.Domain.Matches;
using PitchMate.Domain.Rating;
using PitchMate.Domain.Squads;
using MatchErrorCode = PitchMate.Domain.Matches.MatchErrorCode;
using MatchResult = PitchMate.Domain.Matches.Result<PitchMate.Application.Matches.UseCases.UpdateMatchCostResult>;
using PaymentResult = PitchMate.Domain.Matches.Result<PitchMate.Application.Matches.UseCases.SetParticipantPaymentStatusResult>;

namespace PitchMate.Application.Tests.Matches;

/// <summary>
/// Unit tests for <see cref="UpdateMatchCostHandler"/> and
/// <see cref="SetParticipantPaymentStatusHandler"/>, covering authorisation, pending-deletion squad
/// rejection, validation, clearing behaviour, and persistence atomicity.
/// </summary>
public sealed class MatchCostHandlersTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MatchDay = Now.AddDays(3);

    [Fact]
    public async Task UpdateMatchCost_OwnerCanSetAndClearCost()
    {
        Fixture f = Fixture.Create(SquadRole.Owner, totalCost: null);

        MatchResult setResult = await f.UpdateCostHandler.HandleAsync(
            new UpdateMatchCostCommand(f.ActingUserId, f.Match.Id, 60.00m, CurrencyCode.EUR, "  IBAN ref  "),
            CancellationToken.None);

        Assert.True(setResult.IsSuccess);
        Assert.Equal(60.00m, setResult.Value!.TotalCost);
        Assert.Equal(CurrencyCode.EUR, setResult.Value.Currency);
        Assert.Equal("IBAN ref", setResult.Value.PaymentNotes);
        Assert.Equal(1, f.UnitOfWork.SaveCount);

        // Mark a player paid, then clear cost -> paid flag resets.
        PaymentResult paid = await f.SetPaymentHandler.HandleAsync(
            new SetParticipantPaymentStatusCommand(f.ActingUserId, f.Match.Id, f.Player.Id, true),
            CancellationToken.None);
        Assert.True(paid.IsSuccess);
        Assert.True(f.Match.Participants.Single(p => p.SquadMembershipId == f.Player.Id).IsPaid);

        MatchResult cleared = await f.UpdateCostHandler.HandleAsync(
            new UpdateMatchCostCommand(f.ActingUserId, f.Match.Id, null, null, null),
            CancellationToken.None);
        Assert.True(cleared.IsSuccess);
        Assert.Null(cleared.Value!.TotalCost);
        Assert.Equal(CurrencyCode.GBP, cleared.Value.Currency);
        Assert.Null(cleared.Value.PaymentNotes);
        Assert.False(f.Match.Participants.Single(p => p.SquadMembershipId == f.Player.Id).IsPaid);
        Assert.Equal(3, f.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task UpdateMatchCost_RejectsMemberAndPendingDeletionAndMissingMatch()
    {
        Fixture memberFixture = Fixture.Create(SquadRole.Member, totalCost: null);
        MatchResult memberDenied = await memberFixture.UpdateCostHandler.HandleAsync(
            new UpdateMatchCostCommand(memberFixture.ActingUserId, memberFixture.Match.Id, 50m, CurrencyCode.GBP, null),
            CancellationToken.None);
        Assert.False(memberDenied.IsSuccess);
        Assert.Equal(MatchErrorCode.Unauthorized, memberDenied.Error!.Code);
        Assert.Equal(0, memberFixture.UnitOfWork.SaveCount);

        Fixture deletingFixture = Fixture.Create(SquadRole.Owner, totalCost: null, pendingDeletion: true);
        MatchResult deletingDenied = await deletingFixture.UpdateCostHandler.HandleAsync(
            new UpdateMatchCostCommand(deletingFixture.ActingUserId, deletingFixture.Match.Id, 50m, CurrencyCode.GBP, null),
            CancellationToken.None);
        Assert.False(deletingDenied.IsSuccess);
        Assert.Equal(MatchErrorCode.Unauthorized, deletingDenied.Error!.Code);
        Assert.Equal(0, deletingFixture.UnitOfWork.SaveCount);

        MatchResult missingDenied = await memberFixture.UpdateCostHandler.HandleAsync(
            new UpdateMatchCostCommand(memberFixture.ActingUserId, Guid.NewGuid(), 50m, CurrencyCode.GBP, null),
            CancellationToken.None);
        Assert.False(missingDenied.IsSuccess);
        Assert.Equal(MatchErrorCode.Unauthorized, missingDenied.Error!.Code);
    }

    [Fact]
    public async Task SetParticipantPaymentStatus_AdminTogglesPaidAndUnpaid()
    {
        Fixture f = Fixture.Create(SquadRole.Admin, totalCost: 60m);

        PaymentResult markedPaid = await f.SetPaymentHandler.HandleAsync(
            new SetParticipantPaymentStatusCommand(f.ActingUserId, f.Match.Id, f.Player.Id, true),
            CancellationToken.None);
        Assert.True(markedPaid.IsSuccess);
        Assert.True(markedPaid.Value!.IsPaid);
        Assert.Equal(Now, markedPaid.Value.PaidAt);

        PaymentResult markedUnpaid = await f.SetPaymentHandler.HandleAsync(
            new SetParticipantPaymentStatusCommand(f.ActingUserId, f.Match.Id, f.Player.Id, false),
            CancellationToken.None);
        Assert.True(markedUnpaid.IsSuccess);
        Assert.False(markedUnpaid.Value!.IsPaid);
        Assert.Null(markedUnpaid.Value.PaidAt);
        Assert.Equal(2, f.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task SetParticipantPaymentStatus_RejectsMemberPendingDeletionAndFreeMatch()
    {
        Fixture memberFixture = Fixture.Create(SquadRole.Member, totalCost: 60m);
        PaymentResult memberDenied = await memberFixture.SetPaymentHandler.HandleAsync(
            new SetParticipantPaymentStatusCommand(memberFixture.ActingUserId, memberFixture.Match.Id, memberFixture.Player.Id, true),
            CancellationToken.None);
        Assert.False(memberDenied.IsSuccess);
        Assert.Equal(MatchErrorCode.Unauthorized, memberDenied.Error!.Code);

        Fixture deletingFixture = Fixture.Create(SquadRole.Admin, totalCost: 60m, pendingDeletion: true);
        PaymentResult deletingDenied = await deletingFixture.SetPaymentHandler.HandleAsync(
            new SetParticipantPaymentStatusCommand(deletingFixture.ActingUserId, deletingFixture.Match.Id, deletingFixture.Player.Id, true),
            CancellationToken.None);
        Assert.False(deletingDenied.IsSuccess);
        Assert.Equal(MatchErrorCode.Unauthorized, deletingDenied.Error!.Code);

        Fixture freeFixture = Fixture.Create(SquadRole.Owner, totalCost: null);
        PaymentResult freeDenied = await freeFixture.SetPaymentHandler.HandleAsync(
            new SetParticipantPaymentStatusCommand(freeFixture.ActingUserId, freeFixture.Match.Id, freeFixture.Player.Id, true),
            CancellationToken.None);
        Assert.False(freeDenied.IsSuccess);
        Assert.Equal(MatchErrorCode.InvalidState, freeDenied.Error!.Code);
        Assert.Equal(0, freeFixture.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task Handlers_ValidateEmptyIdentifiers()
    {
        Fixture f = Fixture.Create(SquadRole.Owner, totalCost: 60m);

        Assert.Equal(
            MatchErrorCode.ValidationFailed,
            (await f.UpdateCostHandler.HandleAsync(new UpdateMatchCostCommand(Guid.Empty, f.Match.Id, 10m, null, null), CancellationToken.None)).Error!.Code);
        Assert.Equal(
            MatchErrorCode.ValidationFailed,
            (await f.UpdateCostHandler.HandleAsync(new UpdateMatchCostCommand(f.ActingUserId, Guid.Empty, 10m, null, null), CancellationToken.None)).Error!.Code);
        Assert.Equal(
            MatchErrorCode.ValidationFailed,
            (await f.SetPaymentHandler.HandleAsync(new SetParticipantPaymentStatusCommand(f.ActingUserId, f.Match.Id, Guid.Empty, true), CancellationToken.None)).Error!.Code);
    }

    private sealed class Fixture
    {
        public Guid ActingUserId { get; }
        public Match Match { get; }
        public SquadMembership Player { get; }
        public CountingUnitOfWork UnitOfWork { get; }
        public UpdateMatchCostHandler UpdateCostHandler { get; }
        public SetParticipantPaymentStatusHandler SetPaymentHandler { get; }

        private Fixture(Guid actingUserId, Match match, SquadMembership player, CountingUnitOfWork uow, UpdateMatchCostHandler updateCost, SetParticipantPaymentStatusHandler setPayment)
        {
            ActingUserId = actingUserId;
            Match = match;
            Player = player;
            UnitOfWork = uow;
            UpdateCostHandler = updateCost;
            SetPaymentHandler = setPayment;
        }

        public static Fixture Create(SquadRole role, decimal? totalCost, bool pendingDeletion = false)
        {
            Guid squadId = Guid.NewGuid();
            Guid userId = Guid.NewGuid();
            SquadMembership acting = role == SquadRole.Owner
                ? SquadMembership.CreateOwner(squadId, userId, "Actor").Value!
                : SquadMembership.CreateRegistered(squadId, userId, "Actor").Value!;
            if (role == SquadRole.Admin)
            {
                acting.PromoteToAdmin();
            }

            Match match = Match.CreateDraft(Guid.NewGuid(), squadId, "Powerleague", [MatchDay], Now, totalCost: totalCost).Value!;
            Assert.True(match.Confirm(MatchDay, []).IsSuccess);
            Assert.True(match.AddParticipant(acting).IsSuccess);

            var matches = new SingleMatchRepository(match);
            var memberships = new SingleMembershipRepository(acting, pendingDeletion);
            var uow = new CountingUnitOfWork();
            var clock = new FixedClock(Now);

            return new Fixture(
                userId,
                match,
                acting,
                uow,
                new UpdateMatchCostHandler(matches, memberships, uow),
                new SetParticipantPaymentStatusHandler(matches, memberships, uow, clock));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        public int SaveCount { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.FromResult(1);
        }
    }

    private sealed class SingleMatchRepository(Match match) : IMatchRepository
    {
        public Task AddAsync(Match m, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<Match?> GetByIdAsync(Guid matchId, CancellationToken cancellationToken) =>
            Task.FromResult(matchId == match.Id ? match : null);
        public Task<IReadOnlyList<Match>> GetForSquadAsync(Guid squadId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Match>>(match.SquadId == squadId ? [match] : []);
        public Task<IReadOnlyList<Match>> ListChronologicalCompletedForSquadAsync(Guid squadId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Match>>([]);
    }

    private sealed class SingleMembershipRepository(SquadMembership acting, bool pendingDeletion) : ISquadMembershipRepository
    {
        public Task<SquadMembership?> GetByUserAndSquadAsync(Guid userId, Guid squadId, CancellationToken cancellationToken) =>
            Task.FromResult(userId == acting.UserId && squadId == acting.SquadId ? acting : null);
        public Task<bool> IsSquadPendingDeletionAsync(Guid squadId, CancellationToken cancellationToken) =>
            Task.FromResult(pendingDeletion);
        public Task AddAsync(SquadMembership membership, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SquadMembership?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<SquadMembership>> ListForSquadAsync(Guid squadId, bool activeOnly, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<SquadMembership>> ListForUserAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> DisplayNameTakenAsync(Guid squadId, string normalisedName, Guid? excludingMembershipId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SquadMembership?> GetOwnerAsync(Guid squadId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void RemovePermanently(SquadMembership membership) => throw new NotSupportedException();
    }
}

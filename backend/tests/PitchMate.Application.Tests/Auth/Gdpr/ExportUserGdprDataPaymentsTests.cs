using PitchMate.Application.Auth.Abstractions;
using PitchMate.Application.Auth.Gdpr;
using PitchMate.Application.Matches.Abstractions;
using PitchMate.Application.Squads.Abstractions;
using PitchMate.Domain.Auth;
using PitchMate.Domain.Matches;
using PitchMate.Domain.Squads;

namespace PitchMate.Application.Tests.Auth.Gdpr;

/// <summary>
/// Verifies that <see cref="ExportUserGdprDataHandler"/> populates <see cref="UserGdprDataPackage.Payments"/>
/// for priced matches the user participated in (explicitly marked as in-app tracking) and omits free matches.
/// </summary>
public sealed class ExportUserGdprDataPaymentsTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MatchDay = Now.AddDays(3);

    [Fact]
    public async Task Export_IncludesPricedMatchSharesAndOmitsFreeMatches()
    {
        var user = User.Create("Alex", "alex@example.com");
        var squad = Squad.Create("Thursday 5s").Value!;
        var membership = SquadMembership.CreateRegistered(squad.Id, user.Id, "Alex").Value!;
        var otherMembership = SquadMembership.CreateRegistered(squad.Id, Guid.NewGuid(), "Sam").Value!;

        Match priced = Match.CreateDraft(
            Guid.NewGuid(), squad.Id, "Powerleague", [MatchDay], Now, totalCost: 20.00m, currency: CurrencyCode.GBP).Value!;
        Assert.True(priced.Confirm(MatchDay, []).IsSuccess);
        Assert.True(priced.AddParticipant(membership).IsSuccess);
        Assert.True(priced.AddParticipant(otherMembership).IsSuccess);
        DateTimeOffset paidAt = MatchDay.AddHours(2);
        Assert.True(priced.SetParticipantPaymentStatus(membership.Id, true, paidAt).IsSuccess);

        Match free = Match.CreateDraft(Guid.NewGuid(), squad.Id, "Park Pitch", [MatchDay.AddDays(7)], Now).Value!;
        Assert.True(free.Confirm(MatchDay.AddDays(7), []).IsSuccess);
        Assert.True(free.AddParticipant(membership).IsSuccess);

        var handler = new ExportUserGdprDataHandler(
            new FakeUsers(user),
            new FakeIdentities(),
            new FakeMemberships(membership),
            new FakeSquads(squad),
            new FakeMatches([priced, free]),
            new FixedClock(Now));

        var result = await handler.HandleAsync(new ExportUserGdprDataCommand(user.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        UserGdprPaymentRecord payment = Assert.Single(result.Value!.Payments);
        Assert.Equal(10.00m, payment.Amount);
        Assert.Equal("GBP", payment.Currency);
        Assert.Equal(paidAt, payment.Date);
        Assert.Contains("Powerleague", payment.Description, StringComparison.Ordinal);
        Assert.Contains("Paid", payment.Description, StringComparison.Ordinal);
        Assert.Contains("in-app tracking", payment.Description, StringComparison.Ordinal);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeUsers(User user) : IUserRepository
    {
        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct) => Task.FromResult(id == user.Id ? user : null);
        public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(User u, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeIdentities : IAuthIdentityRepository
    {
        public Task<IReadOnlyList<AuthIdentity>> ListForUserAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AuthIdentity>>([]);
        public Task<AuthIdentity?> FindByProviderKeyAsync(AuthProvider provider, string providerUserId, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(AuthIdentity identity, CancellationToken ct) => throw new NotSupportedException();
        public void Remove(AuthIdentity identity) => throw new NotSupportedException();
    }

    private sealed class FakeMemberships(SquadMembership m) : ISquadMembershipRepository
    {
        public Task<IReadOnlyList<SquadMembership>> ListForUserAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SquadMembership>>(userId == m.UserId ? [m] : []);
        public Task AddAsync(SquadMembership membership, CancellationToken ct) => throw new NotSupportedException();
        public Task<SquadMembership?> GetByIdAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task<SquadMembership?> GetByUserAndSquadAsync(Guid userId, Guid squadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<SquadMembership>> ListForSquadAsync(Guid squadId, bool activeOnly, CancellationToken ct) => throw new NotSupportedException();
        public Task<SquadMembership?> GetOwnerAsync(Guid squadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsSquadPendingDeletionAsync(Guid squadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> DisplayNameTakenAsync(Guid squadId, string normalisedName, Guid? excludingMembershipId, CancellationToken ct) => throw new NotSupportedException();
        public void RemovePermanently(SquadMembership membership) => throw new NotSupportedException();
    }

    private sealed class FakeSquads(Squad s) : ISquadRepository
    {
        public Task<Squad?> GetByIdIncludingDeletedAsync(Guid squadId, CancellationToken ct) =>
            Task.FromResult(squadId == s.Id ? s : null);
        public Task AddAsync(Squad squad, CancellationToken ct) => throw new NotSupportedException();
        public Task<Squad?> GetByIdAsync(Guid squadId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Squad>> ListForUserAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Squad>> ListPurgeDueAsync(DateTimeOffset asOf, CancellationToken ct) => throw new NotSupportedException();
        public void RemovePermanently(Squad squad) => throw new NotSupportedException();
    }

    private sealed class FakeMatches(IReadOnlyList<Match> matches) : IMatchRepository
    {
        public Task<IReadOnlyList<Match>> GetForSquadAsync(Guid squadId, CancellationToken ct) =>
            Task.FromResult(matches);
        public Task AddAsync(Match match, CancellationToken ct) => throw new NotSupportedException();
        public Task<Match?> GetByIdAsync(Guid matchId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Match>> ListChronologicalCompletedForSquadAsync(Guid squadId, CancellationToken ct) => throw new NotSupportedException();
    }
}

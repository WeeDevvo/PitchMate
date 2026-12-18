using PitchMate.Domain.Matches;
using SquadMembership = PitchMate.Domain.Squads.SquadMembership;

namespace PitchMate.Domain.Tests.Matches;

/// <summary>
/// Unit tests for match cost configuration, clearing behaviour, and manual participant payment status
/// transitions across all six match lifecycle states.
/// </summary>
public class MatchCostTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MatchDay = Now.AddDays(3);
    private static readonly Guid SquadId = Guid.NewGuid();

    [Fact]
    public void MatchCost_Create_AcceptsValidInputAndTrimsNotes()
    {
        Result<MatchCost> result = MatchCost.Create(60.50m, CurrencyCode.EUR, "  Bank ref: Match 1  ");

        Assert.True(result.IsSuccess);
        Assert.Equal(60.50m, result.Value!.TotalAmount);
        Assert.Equal(CurrencyCode.EUR, result.Value.Currency);
        Assert.Equal("Bank ref: Match 1", result.Value.PaymentNotes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10000.01)]
    [InlineData(12.345)]
    public void MatchCost_Create_RejectsInvalidAmounts(decimal amount)
    {
        Result<MatchCost> result = MatchCost.Create(amount, CurrencyCode.GBP, null);

        Assert.False(result.IsSuccess);
        Assert.Equal(MatchErrorCode.ValidationFailed, result.Error!.Code);
    }

    [Fact]
    public void MatchCost_Create_RejectsInvalidCurrencyAndLongNotes()
    {
        Result<MatchCost> badCurrency = MatchCost.Create(50m, (CurrencyCode)99, null);
        Assert.False(badCurrency.IsSuccess);
        Assert.Equal(MatchErrorCode.ValidationFailed, badCurrency.Error!.Code);

        string longNotes = new('x', MatchCost.PaymentNotesMaxLength + 1);
        Result<MatchCost> badNotes = MatchCost.Create(50m, CurrencyCode.GBP, longNotes);
        Assert.False(badNotes.IsSuccess);
        Assert.Equal(MatchErrorCode.ValidationFailed, badNotes.Error!.Code);
    }

    [Fact]
    public void MatchCost_Create_WhitespaceNotesBecomesNull()
    {
        Result<MatchCost> result = MatchCost.Create(MatchCost.MaxAmount, CurrencyCode.USD, "   \t  ");

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value!.PaymentNotes);
    }

    [Fact]
    public void CreateDraft_WithNoOrZeroCost_ProducesFreeMatch()
    {
        Match matchNull = Match.CreateDraft(Guid.NewGuid(), SquadId, "Pitch 1", [MatchDay], Now).Value!;
        Assert.Null(matchNull.TotalCost);
        Assert.Equal(CurrencyCode.GBP, matchNull.Currency);
        Assert.Null(matchNull.PaymentNotes);

        Match matchZero = Match.CreateDraft(
            Guid.NewGuid(),
            SquadId,
            "Pitch 2",
            [MatchDay],
            Now,
            totalCost: 0m,
            currency: CurrencyCode.EUR,
            paymentNotes: "Should be cleared").Value!;
        Assert.Null(matchZero.TotalCost);
        Assert.Equal(CurrencyCode.GBP, matchZero.Currency);
        Assert.Null(matchZero.PaymentNotes);
    }

    [Fact]
    public void CreateDraft_WithValidCost_StoresConfiguration()
    {
        Match match = Match.CreateDraft(
            Guid.NewGuid(),
            SquadId,
            "Powerleague",
            [MatchDay],
            Now,
            totalCost: 60m,
            currency: CurrencyCode.GBP,
            paymentNotes: "Pay Sam via Monzo").Value!;

        Assert.Equal(60m, match.TotalCost);
        Assert.Equal(CurrencyCode.GBP, match.Currency);
        Assert.Equal("Pay Sam via Monzo", match.PaymentNotes);
    }

    [Fact]
    public void CreateDraft_RejectsNegativeCostAndInvalidCurrency()
    {
        Result<Match> negative = Match.CreateDraft(
            Guid.NewGuid(), SquadId, "Pitch", [MatchDay], Now, totalCost: -10m);
        Assert.False(negative.IsSuccess);
        Assert.Equal(MatchErrorCode.ValidationFailed, negative.Error!.Code);

        Result<Match> badCurrency = Match.CreateDraft(
            Guid.NewGuid(), SquadId, "Pitch", [MatchDay], Now, totalCost: 0m, currency: (CurrencyCode)42);
        Assert.False(badCurrency.IsSuccess);
        Assert.Equal(MatchErrorCode.ValidationFailed, badCurrency.Error!.Code);
    }

    [Fact]
    public void UpdateCost_RejectedWhenCancelled_AllowedInCompleted()
    {
        Match cancelled = Match.CreateDraft(Guid.NewGuid(), SquadId, "Pitch", [MatchDay], Now).Value!;
        Assert.True(cancelled.Cancel().IsSuccess);
        Result refused = cancelled.UpdateCost(40m, CurrencyCode.GBP, "ref");
        Assert.False(refused.IsSuccess);
        Assert.Equal(MatchErrorCode.InvalidState, refused.Error!.Code);

        (Match completed, _) = CompletedMatch(totalCost: 50m);
        Result updated = completed.UpdateCost(60m, CurrencyCode.EUR, "Updated notes");
        Assert.True(updated.IsSuccess);
        Assert.Equal(60m, completed.TotalCost);
        Assert.Equal(CurrencyCode.EUR, completed.Currency);
        Assert.Equal("Updated notes", completed.PaymentNotes);
    }

    [Fact]
    public void UpdateCost_ClearingCostResetsAllParticipantPaymentStatuses()
    {
        (Match match, List<SquadMembership> players) = ConfirmedMatch(totalCost: 60m);
        DateTimeOffset paidTime = Now.AddHours(2);

        Assert.True(match.SetParticipantPaymentStatus(players[0].Id, true, paidTime).IsSuccess);
        Assert.True(match.SetParticipantPaymentStatus(players[1].Id, true, paidTime).IsSuccess);

        Result cleared = match.UpdateCost(null, null, "ignored");
        Assert.True(cleared.IsSuccess);
        Assert.Null(match.TotalCost);
        Assert.Equal(CurrencyCode.GBP, match.Currency);
        Assert.Null(match.PaymentNotes);
        Assert.All(match.Participants, p =>
        {
            Assert.False(p.IsPaid);
            Assert.Null(p.PaidAt);
        });
    }

    [Fact]
    public void SetParticipantPaymentStatus_EnforcesStateAndCostAndParticipantRules()
    {
        Match draft = Match.CreateDraft(Guid.NewGuid(), SquadId, "Pitch", [MatchDay], Now, totalCost: 60m).Value!;
        Assert.Equal(
            MatchErrorCode.InvalidState,
            draft.SetParticipantPaymentStatus(Guid.NewGuid(), true, Now).Error!.Code);

        Assert.True(draft.Cancel().IsSuccess);
        Assert.Equal(
            MatchErrorCode.InvalidState,
            draft.SetParticipantPaymentStatus(Guid.NewGuid(), true, Now).Error!.Code);

        (Match freeMatch, List<SquadMembership> freePlayers) = ConfirmedMatch(totalCost: null);
        Assert.Equal(
            MatchErrorCode.InvalidState,
            freeMatch.SetParticipantPaymentStatus(freePlayers[0].Id, true, Now).Error!.Code);

        (Match pricedMatch, _) = ConfirmedMatch(totalCost: 60m);
        Assert.Equal(
            MatchErrorCode.NotAParticipant,
            pricedMatch.SetParticipantPaymentStatus(Guid.NewGuid(), true, Now).Error!.Code);
    }

    [Fact]
    public void SetParticipantPaymentStatus_SupportsGuestsAndIsIdempotent()
    {
        (Match match, List<SquadMembership> players) = CompletedMatch(totalCost: 60m);
        SquadMembership guest = players[^1];
        Assert.True(guest.IsGuest);

        DateTimeOffset firstPaidAt = Now.AddDays(4);
        DateTimeOffset secondCallAt = Now.AddDays(5);

        Assert.True(match.SetParticipantPaymentStatus(guest.Id, true, firstPaidAt).IsSuccess);
        MatchParticipant participant = match.Participants.Single(p => p.SquadMembershipId == guest.Id);
        Assert.True(participant.IsPaid);
        Assert.Equal(firstPaidAt, participant.PaidAt);

        // Idempotent repeat does not overwrite original PaidAt.
        Assert.True(match.SetParticipantPaymentStatus(guest.Id, true, secondCallAt).IsSuccess);
        Assert.Equal(firstPaidAt, participant.PaidAt);

        // Marking unpaid clears PaidAt.
        Assert.True(match.SetParticipantPaymentStatus(guest.Id, false, secondCallAt).IsSuccess);
        Assert.False(participant.IsPaid);
        Assert.Null(participant.PaidAt);
    }

    private static (Match Match, List<SquadMembership> Players) ConfirmedMatch(decimal? totalCost)
    {
        Match match = Match.CreateDraft(Guid.NewGuid(), SquadId, "Riverside", [MatchDay], Now, totalCost: totalCost).Value!;
        Assert.True(match.Confirm(MatchDay, []).IsSuccess);

        var players = Enumerable.Range(1, 9)
            .Select(i => SquadMembership.CreateRegistered(SquadId, Guid.NewGuid(), $"Player {i}").Value!)
            .ToList();
        players.Add(SquadMembership.CreateGuest(SquadId, "Guest 1", skillTier: null, lawfulBasisAckAt: Now).Value!);

        foreach (SquadMembership player in players)
        {
            Assert.True(match.AddParticipant(player).IsSuccess);
        }

        return (match, players);
    }

    private static (Match Match, List<SquadMembership> Players) CompletedMatch(decimal? totalCost)
    {
        (Match match, List<SquadMembership> players) = ConfirmedMatch(totalCost);

        var proposal = new ProposedTeam[]
        {
            new("Reds", BibFlag: true, [.. players.Take(5).Select(p => p.Id)]),
            new("Blues", BibFlag: false, [.. players.Skip(5).Select(p => p.Id)]),
        };
        Assert.True(match.ApplyTeamProposal(proposal).IsSuccess);
        Assert.True(match.Lock().IsSuccess);
        Assert.True(match.Start(MatchDay).IsSuccess);

        var teamIds = match.Teams.Select(t => t.Id).ToList();
        var result = new MatchResult(ResultFidelity.Basic, [new(teamIds[0], 3), new(teamIds[1], 2)]);
        Assert.True(match.RecordResult(result, liveTrackingEnabled: false).IsSuccess);
        Assert.True(match.Complete(MatchDay.AddHours(1)).IsSuccess);
        return (match, players);
    }
}

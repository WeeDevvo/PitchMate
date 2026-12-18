using PitchMate.Domain.Common;
using PitchMate.Domain.Rating;
using PitchMate.Domain.Squads;

// Alias the rating value type: within PitchMate.Domain.Matches the unqualified name `Rating`
// otherwise binds to the sibling namespace PitchMate.Domain.Rating rather than the Rating record.
using PlayerRating = PitchMate.Domain.Rating.Rating;

namespace PitchMate.Domain.Matches;

/// <summary>
/// The aggregate root representing a single game within one squad. A match is drafted by an
/// admin with a location and a set of candidate days, then walks the lifecycle
/// <see cref="MatchState.GatheringAvailability"/> → <see cref="MatchState.Confirmed"/> →
/// <see cref="MatchState.TeamsRolled"/> → <see cref="MatchState.InProgress"/> →
/// <see cref="MatchState.Completed"/>, with an admin-initiated <see cref="MatchState.Cancelled"/>
/// terminal state reachable before play.
/// <para>
/// Deriving from <see cref="BaseEntity"/> supplies the GUID v7 key, audit fields, and soft-delete
/// state; a caller-supplied non-empty id is retained to support idempotent client-assigned writes
/// (Requirement 13.1, 1.7). The type uses only the .NET base class library and existing Domain
/// types, keeping Domain free of framework concerns (Requirement 16.1).
/// </para>
/// </summary>
public sealed class Match : BaseEntity
{
    /// <summary>The minimum trimmed length of a match location.</summary>
    public const int LocationMinLength = 1;

    /// <summary>The maximum trimmed length of a match location.</summary>
    public const int LocationMaxLength = 200;

    /// <summary>The minimum number of candidate days a draft may carry.</summary>
    public const int CandidateDayMinCount = 1;

    /// <summary>The maximum number of candidate days a draft may carry.</summary>
    public const int CandidateDayMaxCount = 14;

    /// <summary>The minimum number of players a team may carry at lock (Requirement 8.5).</summary>
    public const int TeamMinSize = 5;

    /// <summary>The maximum number of players a team may carry at lock (Requirement 8.5).</summary>
    public const int TeamMaxSize = 8;

    /// <summary>The minimum trimmed length of a team name at lock (Requirement 8.5).</summary>
    public const int TeamNameMinLength = 1;

    /// <summary>The maximum trimmed length of a team name at lock (Requirement 8.5).</summary>
    public const int TeamNameMaxLength = 50;

    private readonly List<CandidateDay> _candidateDays = [];
    private readonly List<AvailabilityResponse> _availabilityResponses = [];
    private readonly List<MatchParticipant> _participants = [];
    private readonly List<MatchTeam> _teams = [];

    /// <summary>Parameterless constructor reserved for the persistence layer.</summary>
    private Match()
    {
        Location = string.Empty;
    }

    private Match(
        Guid id,
        Guid squadId,
        string location,
        IEnumerable<CandidateDay> candidateDays,
        decimal? totalCost = null,
        CurrencyCode currency = CurrencyCode.GBP,
        string? paymentNotes = null)
        : base(id)
    {
        SquadId = squadId;
        Location = location;
        State = MatchState.GatheringAvailability;
        TotalCost = totalCost;
        Currency = currency;
        PaymentNotes = paymentNotes;
        _candidateDays.AddRange(candidateDays);
    }

    /// <summary>The identity of the squad that owns this match. Every match belongs to exactly one squad.</summary>
    public Guid SquadId { get; private set; }

    /// <summary>The current lifecycle state of the match.</summary>
    public MatchState State { get; private set; }

    /// <summary>
    /// The single candidate day an admin selected when confirming the match, becoming the match's
    /// scheduled date-and-time, or <see langword="null"/> while the match is still gathering
    /// availability (Requirement 6.1). Set only on a successful <see cref="Confirm"/>.
    /// </summary>
    public CandidateDay? ConfirmedDay { get; private set; }

    /// <summary>The trimmed, free-text place the match is played (1..200 characters).</summary>
    public string Location { get; private set; }

    /// <summary>The distinct candidate days on which members mark availability while gathering availability.</summary>
    public IReadOnlyCollection<CandidateDay> CandidateDays => _candidateDays;

    /// <summary>
    /// The availability responses currently stored for this match, at most one per squad membership
    /// (Requirement 4.2). A membership with no stored response is absent from this collection, which
    /// is distinct from a stored response marking an empty subset of candidate days (Requirement 4.7).
    /// </summary>
    public IReadOnlyCollection<AvailabilityResponse> AvailabilityResponses => _availabilityResponses;

    /// <summary>
    /// The match's playing pool. Participants are seeded on a successful <see cref="Confirm"/>, one
    /// per active member whose availability response marks the confirmed day, guests included when an
    /// admin marked their availability (Requirement 6.5); further guests can be added by an admin once
    /// the match is <see cref="MatchState.Confirmed"/>. A membership appears at most once (Requirement 7.4).
    /// </summary>
    public IReadOnlyCollection<MatchParticipant> Participants => _participants;

    /// <summary>
    /// The match's current working teams, set by applying a team proposal and adjusted by an admin
    /// before locking (Requirement 8.1, 8.3). Empty until a proposal is applied. Together the teams
    /// partition the match's participants exactly — every participant on exactly one team, none
    /// unassigned, none duplicated (Requirement 8.2). Distinct from the immutable
    /// <see cref="KickoffLineup"/> captured at lock.
    /// </summary>
    public IReadOnlyCollection<MatchTeam> Teams => _teams;

    /// <summary>
    /// The immutable snapshot of teams and rosters captured when teams were last locked — the match's
    /// single rating unit — or <see langword="null"/> before the first successful <see cref="Lock"/>
    /// (Requirement 10.1). Re-locking while <see cref="MatchState.TeamsRolled"/> replaces it wholesale
    /// (Requirement 9.3).
    /// </summary>
    public KickoffLineup? KickoffLineup { get; private set; }

    /// <summary>
    /// The recorded result of the played match — its fidelity and each team's final score — or
    /// <see langword="null"/> before a result has been recorded (Requirement 11.2, 11.3). Set only by
    /// a successful <see cref="RecordResult"/>; every rejected recording leaves it unchanged
    /// (Requirement 11.6, 11.7).
    /// </summary>
    public MatchResult? RecordedResult { get; private set; }

    /// <summary>
    /// The instant the match kicked off, or <see langword="null"/> before it starts. Set by
    /// <see cref="Start"/>; live tracking derives each event's match minute from it. Matches started
    /// before the instant was recorded keep <see langword="null"/>.
    /// </summary>
    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>
    /// The instant the match was completed and its rating update applied, or <see langword="null"/>
    /// before completion. Set only by the first successful <see cref="Complete"/>; it is the stable
    /// replay ordering key, tie-broken by <see cref="BaseEntity.Id"/> via
    /// <see cref="PitchMate.Domain.Common.ChronologicalOrder"/> (Requirement 12.1, 12.4). Once set it
    /// is never changed — an idempotent re-completion leaves it untouched (Requirement 12.7, 13.2).
    /// </summary>
    public DateTimeOffset? CompletedAt { get; private set; }

    /// <summary>
    /// The optional total pitch fee configured for this match, or <see langword="null"/> when the
    /// match is free. Used strictly for in-app cost splitting and manual payment tracking.
    /// </summary>
    public decimal? TotalCost { get; private set; }

    /// <summary>
    /// The currency for <see cref="TotalCost"/>. Defaults to <see cref="CurrencyCode.GBP"/>.
    /// </summary>
    public CurrencyCode Currency { get; private set; } = CurrencyCode.GBP;

    /// <summary>
    /// Optional trimmed plain-text payment instructions supplied by an organiser (e.g. bank transfer
    /// reference), or <see langword="null"/> when absent or when the match has no cost.
    /// </summary>
    public string? PaymentNotes { get; private set; }

    /// <summary>
    /// Creates a match draft in <see cref="MatchState.GatheringAvailability"/> for
    /// <paramref name="squadId"/> (Requirement 1.1, 2.2). The draft is created only when every
    /// validation rule holds; on any failure a validation error is returned and no match is
    /// produced. Validation, in order:
    /// <list type="bullet">
    ///   <item>the trimmed <paramref name="location"/> length is 1..200 (Requirement 1.3);</item>
    ///   <item>the candidate-day count is 1..14 (Requirement 1.4);</item>
    ///   <item>the candidate days are distinct by instant (Requirement 1.5);</item>
    ///   <item>every candidate day is strictly after <paramref name="nowUtc"/> (Requirement 1.6).</item>
    /// </list>
    /// On success the match stores the trimmed location and exactly the supplied days as
    /// <see cref="CandidateDay"/> values. A non-empty <paramref name="id"/> is retained for
    /// idempotent creation; <see cref="Guid.Empty"/> auto-generates a GUID v7 (Requirement 13.1).
    /// Audit fields are populated by <see cref="BaseEntity"/> at persistence (Requirement 1.7).
    /// </summary>
    /// <param name="id">The caller-supplied GUID v7 identity, or <see cref="Guid.Empty"/> to auto-generate one.</param>
    /// <param name="squadId">The identity of the owning squad.</param>
    /// <param name="location">The requested match location; leading and trailing whitespace is trimmed.</param>
    /// <param name="candidateDays">The proposed candidate days; must be 1..14, distinct, and strictly future.</param>
    /// <param name="nowUtc">The current instant supplied by the clock, against which future-dating is checked.</param>
    /// <returns>A success carrying the new match, or a validation failure that creates no match.</returns>
    public static Result<Match> CreateDraft(
        Guid id,
        Guid squadId,
        string location,
        IReadOnlyList<DateTimeOffset> candidateDays,
        DateTimeOffset nowUtc,
        decimal? totalCost = null,
        CurrencyCode? currency = null,
        string? paymentNotes = null)
    {
        var trimmed = location?.Trim() ?? string.Empty;
        if (trimmed.Length < LocationMinLength || trimmed.Length > LocationMaxLength)
        {
            return Result<Match>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Match location must be {LocationMinLength} to {LocationMaxLength} characters after trimming."));
        }

        if (candidateDays is null || candidateDays.Count < CandidateDayMinCount || candidateDays.Count > CandidateDayMaxCount)
        {
            return Result<Match>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"A match draft must have {CandidateDayMinCount} to {CandidateDayMaxCount} candidate days."));
        }

        var days = new List<CandidateDay>(candidateDays.Count);
        var seen = new HashSet<CandidateDay>();
        foreach (var day in candidateDays)
        {
            var candidate = new CandidateDay(day);

            if (!seen.Add(candidate))
            {
                return Result<Match>.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    "Candidate days must be distinct."));
            }

            if (candidate.Instant <= nowUtc)
            {
                return Result<Match>.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    "Candidate days must be in the future."));
            }

            days.Add(candidate);
        }

        Result<MatchCost?> costResult = ValidateCostConfiguration(totalCost, currency, paymentNotes);
        if (!costResult.IsSuccess)
        {
            return Result<Match>.Fail(costResult.Error!);
        }

        MatchCost? cost = costResult.Value;
        return Result<Match>.Ok(new Match(
            id,
            squadId,
            trimmed,
            days,
            cost?.TotalAmount,
            cost?.Currency ?? CurrencyCode.GBP,
            cost?.PaymentNotes));
    }

    /// <summary>
    /// Submits an availability response for <paramref name="squadMembershipId"/>, marking the subset of
    /// this match's candidate days given by <paramref name="markedDays"/> (Requirement 4.1). The
    /// operation is an upsert: any prior response for the same membership is replaced, so a membership
    /// retains at most one stored response (Requirement 4.2). Validation, in order:
    /// <list type="bullet">
    ///   <item>the match must be in <see cref="MatchState.GatheringAvailability"/>, else an
    ///   <see cref="MatchErrorCode.InvalidState"/> failure is returned and no response is stored or
    ///   changed (Requirement 4.6);</item>
    ///   <item>every marked day must be one of this match's candidate days; if any are not, a
    ///   <see cref="MatchErrorCode.ValidationFailed"/> failure is returned identifying each offending
    ///   day and the membership's stored response is left unchanged (Requirement 4.4).</item>
    /// </list>
    /// Duplicate marked days that resolve to the same candidate-day instant are collapsed, and a
    /// response marking none of the candidate days is stored as an empty-subset response that is
    /// distinct from the membership having no stored response (Requirement 4.7).
    /// </summary>
    /// <param name="squadMembershipId">The identity of the responding squad membership.</param>
    /// <param name="markedDays">The days the member marks as available; each must be a candidate day. May be empty.</param>
    /// <param name="submittedAt">The instant the response was submitted, recorded on the stored response.</param>
    /// <returns>A success carrying the stored response, or a validation/state failure that leaves stored responses unchanged.</returns>
    public Result<AvailabilityResponse> SubmitAvailability(
        Guid squadMembershipId,
        IReadOnlyList<DateTimeOffset> markedDays,
        DateTimeOffset submittedAt)
    {
        var guard = EnsureState(MatchState.GatheringAvailability);
        if (!guard.IsSuccess)
        {
            return Result<AvailabilityResponse>.Fail(guard.Error!);
        }

        var requested = markedDays ?? [];

        var marked = new List<CandidateDay>(requested.Count);
        var offending = new List<DateTimeOffset>();
        foreach (var day in requested)
        {
            var candidate = new CandidateDay(day);
            if (!_candidateDays.Contains(candidate))
            {
                offending.Add(day);
            }
            else if (!marked.Contains(candidate))
            {
                marked.Add(candidate);
            }
        }

        if (offending.Count > 0)
        {
            var offendingList = string.Join(", ", offending.Select(d => d.ToUniversalTime().ToString("O")));
            return Result<AvailabilityResponse>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Availability response references days that are not candidate days of this match: {offendingList}."));
        }

        _availabilityResponses.RemoveAll(r => r.SquadMembershipId == squadMembershipId);
        var response = new AvailabilityResponse(Id, squadMembershipId, marked, submittedAt);
        _availabilityResponses.Add(response);
        return Result<AvailabilityResponse>.Ok(response);
    }

    /// <summary>
    /// Clears <paramref name="squadMembershipId"/>'s stored availability response, so the membership
    /// reverts to having no stored response (Requirement 4.3). Permitted only while the match is in
    /// <see cref="MatchState.GatheringAvailability"/>; otherwise an <see cref="MatchErrorCode.InvalidState"/>
    /// failure is returned and stored responses are left unchanged (Requirement 4.6). Clearing when the
    /// membership has no stored response is a success that changes nothing.
    /// </summary>
    /// <param name="squadMembershipId">The identity of the membership whose response is cleared.</param>
    /// <returns>A success once cleared, or an <see cref="MatchErrorCode.InvalidState"/> failure.</returns>
    public Result ClearAvailability(Guid squadMembershipId)
    {
        var guard = EnsureState(MatchState.GatheringAvailability);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        _availabilityResponses.RemoveAll(r => r.SquadMembershipId == squadMembershipId);
        return Result.Ok();
    }

    /// <summary>
    /// Returns the stored availability response for <paramref name="squadMembershipId"/>, or
    /// <see langword="null"/> when the membership has no stored response. A returned response marking
    /// an empty subset is distinct from this method returning <see langword="null"/> (Requirement 4.7).
    /// </summary>
    /// <param name="squadMembershipId">The identity of the membership whose response is requested.</param>
    /// <returns>The stored <see cref="AvailabilityResponse"/>, or <see langword="null"/> when none is stored.</returns>
    public AvailabilityResponse? GetAvailabilityResponse(Guid squadMembershipId) =>
        _availabilityResponses.FirstOrDefault(r => r.SquadMembershipId == squadMembershipId);

    /// <summary>
    /// Computes the <see cref="AvailabilityTally"/> for this match from its stored responses and
    /// candidate days (Requirement 5.1). Every candidate day is represented, so a day marked by no
    /// member reports a count of 0 and an empty member set (Requirement 5.2); a member with no stored
    /// response, and a member whose response does not mark a day, are excluded from that day's entry
    /// (Requirement 5.4). The aggregate holds at most one response per member (its upsert semantics),
    /// and the underlying computation resolves a member's single most recent response by submission
    /// time regardless (Requirement 5.3).
    /// <para>
    /// This computation counts exactly the responses stored on the match; scoping to active members is
    /// the caller's (Application layer's) concern, matching how authorisation is handled
    /// outside the aggregate.
    /// </para>
    /// </summary>
    /// <returns>The availability tally computed from this match's candidate days and stored responses.</returns>
    public AvailabilityTally ComputeAvailabilityTally() =>
        AvailabilityTally.Compute(_candidateDays, _availabilityResponses);

    /// <summary>
    /// Produces the <see cref="TeamSheet"/> read model for this match (Requirement 9.1). The sheet
    /// presents the match's <see cref="Location"/>, its <see cref="ConfirmedDay"/>, and each locked
    /// team with its name, bib flag, and roster of members in roster order, indicating the single
    /// bib-wearing team (Requirement 9.2).
    /// <para>
    /// <b>Available whenever a lineup has been locked</b> (match-read-models Requirements 10.4, 10.6):
    /// in <see cref="MatchState.TeamsRolled"/>, and also while the match is
    /// <see cref="MatchState.InProgress"/>, <see cref="MatchState.Completed"/> or cancelled after a lock,
    /// because the captured <see cref="KickoffLineup"/> the sheet projects is immutable and still there.
    /// A match holding no captured lineup returns <see cref="MatchErrorCode.InvalidState"/> and no sheet.
    /// The sheet is projected from the lineup, so a re-lock re-projects to the newly locked teams
    /// (Requirement 9.3).
    /// </para>
    /// <para>
    /// <b>Pure.</b> The aggregate cannot know a membership's <i>current</i> anonymisation state, so the
    /// caller supplies <paramref name="displayNamesByMembership"/>, already resolved by
    /// <see cref="ParticipantDisplayName.Resolve"/>; an identity missing from it resolves to the
    /// placeholder (Requirement 10.7). Value in, value out — no mutation, persistence, clock or I/O
    /// (Requirement 11.8). Squad-scoped visibility is the Application layer's concern.
    /// </para>
    /// </summary>
    /// <param name="displayNamesByMembership">The display-name-at-time of each membership the match rosters or plays, already resolved.</param>
    /// <returns>A success carrying the projected <see cref="TeamSheet"/>, or an <see cref="MatchErrorCode.InvalidState"/> failure that produces no sheet.</returns>
    public Result<TeamSheet> ProduceTeamSheet(IReadOnlyDictionary<Guid, string> displayNamesByMembership)
    {
        ArgumentNullException.ThrowIfNull(displayNamesByMembership);

        // ConfirmedDay cannot be null once a lineup exists — Lock is reachable only after Confirm — but
        // it is checked so the projection's ConfirmedDay is never a bare assertion.
        if (KickoffLineup is null || ConfirmedDay is null)
        {
            return Result<TeamSheet>.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                $"A team sheet requires locked teams, but the match in {State} has none."));
        }

        return Result<TeamSheet>.Ok(TeamSheet.Project(this, displayNamesByMembership));
    }

    /// <summary>
    /// Confirms the match on <paramref name="day"/>, transitioning
    /// <see cref="MatchState.GatheringAvailability"/> → <see cref="MatchState.Confirmed"/> and seeding
    /// the playing pool (Requirement 6.1). Validation, in order — each failure returns without
    /// mutating any state, leaving the match in <see cref="MatchState.GatheringAvailability"/> with no
    /// <see cref="ConfirmedDay"/> and no <see cref="Participants"/>:
    /// <list type="bullet">
    ///   <item>the match must be in <see cref="MatchState.GatheringAvailability"/>, else an
    ///   <see cref="MatchErrorCode.InvalidState"/> failure naming the required and current state is
    ///   returned (Requirement 2.3, 6.8);</item>
    ///   <item><paramref name="day"/> must resolve to one of this match's candidate days, else a
    ///   <see cref="MatchErrorCode.ValidationFailed"/> failure identifying the invalid day is returned
    ///   (Requirement 6.4).</item>
    /// </list>
    /// Availability is a guide, not a gate: any candidate day can be confirmed however few marked it,
    /// and more players join or are added afterwards.
    /// On success the confirmed day becomes the <see cref="ConfirmedDay"/>, the state becomes
    /// <see cref="MatchState.Confirmed"/>, and the participant set is seeded with exactly the supplied
    /// active members whose stored availability response marks the confirmed day, each as a
    /// <see cref="MatchParticipant"/> carrying its display-name-at-time and guest flag (Requirement 6.5).
    /// A guest's response is one an admin marked for it. Scoping <paramref name="activeMembers"/> to
    /// active memberships of the squad is the caller's concern; the aggregate contributes the "response
    /// marks the confirmed day" filter. Duplicate memberships in <paramref name="activeMembers"/> yield
    /// at most one participant (Requirement 7.4).
    /// </summary>
    /// <param name="day">The candidate day to confirm on; must resolve, by instant, to one of the match's candidate days.</param>
    /// <param name="activeMembers">The active memberships of the squad, registered and guest, from which participants are seeded.</param>
    /// <param name="storedResponses">The match's stored availability responses. Responses are written through the availability repository and are not loaded with the match, so a caller working from storage must pass them; when omitted, the responses held on this instance are used. A response for another match is ignored.</param>
    /// <returns>A success once confirmed and seeded, or a validation/state failure that leaves the match unchanged.</returns>
    public Result Confirm(
        DateTimeOffset day,
        IReadOnlyList<ConfirmableMember> activeMembers,
        IReadOnlyCollection<AvailabilityResponse>? storedResponses = null)
    {
        var guard = EnsureState(MatchState.GatheringAvailability);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        var confirmedDay = new CandidateDay(day);
        if (!_candidateDays.Contains(confirmedDay))
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Cannot confirm on {day.ToUniversalTime():O} because it is not a candidate day of this match."));
        }

        // Seed exactly the active members whose stored response marks the confirmed day, guests
        // included. Eligibility (active) is the caller's concern; the aggregate owns the response check.
        var members = activeMembers ?? [];
        IReadOnlyCollection<AvailabilityResponse> responses = storedResponses ?? _availabilityResponses;
        var seeded = new List<MatchParticipant>(members.Count);
        var seenMemberships = new HashSet<Guid>();
        foreach (var member in members)
        {
            if (!seenMemberships.Add(member.SquadMembershipId))
            {
                continue;
            }

            var response = responses.FirstOrDefault(r => r.MatchId == Id && r.SquadMembershipId == member.SquadMembershipId);
            if (response is not null && response.Marks(confirmedDay))
            {
                seeded.Add(new MatchParticipant(Id, member.SquadMembershipId, member.DisplayName, member.IsGuest, rosterPosition: seeded.Count));
            }
        }

        ConfirmedDay = confirmedDay;
        State = MatchState.Confirmed;
        _participants.Clear();
        _participants.AddRange(seeded);
        return Result.Ok();
    }

    /// <summary>
    /// Adds <paramref name="membership"/> to the match's playing pool as a
    /// <see cref="MatchParticipant"/>, capturing its <see cref="SquadMembership.DisplayName"/> as the
    /// display-name-at-time and assigning the next roster position (Requirement 7.1, 7.2). The
    /// participant is registered or guest according to the membership's backing. Validation, in order
    /// — each failure leaves the match's <see cref="Participants"/> unchanged:
    /// <list type="bullet">
    ///   <item>the match must be in <see cref="MatchState.Confirmed"/>, else an
    ///   <see cref="MatchErrorCode.InvalidState"/> failure naming the required and current state is
    ///   returned (Requirement 2.3, 2.5);</item>
    ///   <item>the membership must belong to this match's squad and have
    ///   <see cref="MembershipState.Active"/> state, else a <see cref="MatchErrorCode.ValidationFailed"/>
    ///   failure identifying the ineligible membership is returned (Requirement 7.3);</item>
    ///   <item>the membership must not already be a participant, else an
    ///   <see cref="MatchErrorCode.AlreadyParticipant"/> failure is returned and the membership is
    ///   retained as exactly one participant (Requirement 7.4).</item>
    /// </list>
    /// The Application layer decides who may add whom (an admin adds anyone through
    /// <c>AddParticipant</c>; a member joins themselves through <c>JoinMatch</c>); the aggregate owns
    /// eligibility and the no-duplicate invariant.
    /// </summary>
    /// <param name="membership">The squad membership to add; must belong to this squad and be active.</param>
    /// <returns>A success carrying the new participant, or a state/validation/duplicate failure that leaves the participant set unchanged.</returns>
    public Result<MatchParticipant> AddParticipant(SquadMembership membership)
    {
        ArgumentNullException.ThrowIfNull(membership);

        var guard = EnsureState(MatchState.Confirmed);
        if (!guard.IsSuccess)
        {
            return Result<MatchParticipant>.Fail(guard.Error!);
        }

        if (membership.SquadId != SquadId || membership.State != MembershipState.Active)
        {
            return Result<MatchParticipant>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Membership {membership.Id} is ineligible: it must belong to squad {SquadId} and be active."));
        }

        if (_participants.Any(p => p.SquadMembershipId == membership.Id))
        {
            return Result<MatchParticipant>.Fail(new MatchError(
                MatchErrorCode.AlreadyParticipant,
                $"Membership {membership.Id} is already a participant of this match."));
        }

        var participant = new MatchParticipant(
            Id,
            membership.Id,
            membership.DisplayName,
            membership.IsGuest,
            NextRosterPosition());
        _participants.Add(participant);
        return Result<MatchParticipant>.Ok(participant);
    }

    /// <summary>
    /// Removes the participant backed by <paramref name="squadMembershipId"/> from the match's
    /// playing pool, after which that membership is no longer a <see cref="MatchParticipant"/>
    /// (Requirement 7.2). Validation, in order — each failure leaves the match's
    /// <see cref="Participants"/> unchanged:
    /// <list type="bullet">
    ///   <item>the match must be in <see cref="MatchState.Confirmed"/>, else an
    ///   <see cref="MatchErrorCode.InvalidState"/> failure naming the required and current state is
    ///   returned (Requirement 2.3, 2.5);</item>
    ///   <item>the membership must currently be a participant, else a
    ///   <see cref="MatchErrorCode.NotAParticipant"/> failure is returned (Requirement 7.5).</item>
    /// </list>
    /// Remaining participants keep their existing roster positions. A removed participant is also taken
    /// off any working team, so they can't be carried into the kickoff lineup.
    /// </summary>
    /// <param name="squadMembershipId">The identity of the participant membership to remove.</param>
    /// <returns>A success once removed, or a state/not-a-participant failure that leaves the participant set unchanged.</returns>
    public Result RemoveParticipant(Guid squadMembershipId)
    {
        var guard = EnsureState(MatchState.Confirmed);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        var participant = _participants.FirstOrDefault(p => p.SquadMembershipId == squadMembershipId);
        if (participant is null)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.NotAParticipant,
                $"Membership {squadMembershipId} is not a participant of this match."));
        }

        _participants.Remove(participant);
        foreach (var team in _teams.Where(t => t.Contains(squadMembershipId)))
        {
            team.RemoveParticipant(squadMembershipId);
        }

        return Result.Ok();
    }

    /// <summary>
    /// Returns the next roster position to assign to a newly added participant: one past the highest
    /// existing roster position, or 0 when the pool is empty. Using the maximum (rather than the
    /// count) keeps positions stable and non-colliding across intervening removals.
    /// </summary>
    private int NextRosterPosition() =>
        _participants.Count == 0 ? 0 : _participants.Max(p => p.RosterPosition) + 1;

    /// <summary>
    /// Replaces the match's working teams with those described by <paramref name="teams"/>, the
    /// assignment proposed by the team balancer or built by an admin (Requirement 8.1, 8.3). The
    /// proposal must partition the match's participants exactly: every participant is assigned to
    /// exactly one team, no participant is unassigned, and no participant appears on more than one
    /// team (Requirement 8.2). Applying a proposal does not change the <see cref="State"/> — a
    /// proposal is returned to the admin for adjustment before locking (Requirement 8.1). Permitted
    /// only while the match is in <see cref="MatchState.Confirmed"/> or
    /// <see cref="MatchState.TeamsRolled"/> (a re-roll while already rolled is allowed,
    /// Requirement 9.3); otherwise an <see cref="MatchErrorCode.InvalidState"/> failure is returned
    /// and the working teams are left unchanged. Validation, in order — each failure leaves the
    /// working teams unchanged:
    /// <list type="bullet">
    ///   <item>at least one team must be supplied, else a <see cref="MatchErrorCode.ValidationFailed"/> failure is returned;</item>
    ///   <item>no squad-membership identity may appear on more than one team (Requirement 8.2);</item>
    ///   <item>every assigned identity must be a current participant of the match (Requirement 8.2);</item>
    ///   <item>every participant of the match must be assigned to some team (Requirement 8.2).</item>
    /// </list>
    /// Team-name length, team-size, and single-bib rules are not enforced here; they are validated at
    /// <see cref="Lock"/> (Requirement 8.5, 8.7), so an in-progress adjustment may be temporarily out
    /// of those bounds.
    /// </summary>
    /// <param name="teams">The proposed teams, each carrying a name, a bib flag, and an ordered roster of participant membership ids.</param>
    /// <returns>A success once the working teams are set, or a state/validation failure that leaves them unchanged.</returns>
    public Result ApplyTeamProposal(IReadOnlyList<ProposedTeam> teams)
    {
        var guard = EnsureTeamsEditable();
        if (!guard.IsSuccess)
        {
            return guard;
        }

        if (teams is null || teams.Count == 0)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                "A team proposal must contain at least one team."));
        }

        var participantIds = _participants.Select(p => p.SquadMembershipId).ToHashSet();
        var assigned = new HashSet<Guid>();
        foreach (var team in teams)
        {
            foreach (var membershipId in team.ParticipantMembershipIds ?? [])
            {
                if (!assigned.Add(membershipId))
                {
                    return Result.Fail(new MatchError(
                        MatchErrorCode.ValidationFailed,
                        $"Participant {membershipId} is assigned to more than one team; each participant must be on exactly one team."));
                }

                if (!participantIds.Contains(membershipId))
                {
                    return Result.Fail(new MatchError(
                        MatchErrorCode.ValidationFailed,
                        $"Assigned membership {membershipId} is not a participant of this match."));
                }
            }
        }

        if (assigned.Count != participantIds.Count)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                "Every participant must be assigned to exactly one team; the proposal leaves one or more participants unassigned."));
        }

        _teams.Clear();
        foreach (var team in teams)
        {
            _teams.Add(new MatchTeam(Id, team.TeamName ?? string.Empty, team.BibFlag, team.ParticipantMembershipIds ?? []));
        }

        return Result.Ok();
    }

    /// <summary>
    /// Moves the participant identified by <paramref name="squadMembershipId"/> from its current
    /// working team to the team identified by <paramref name="toTeamId"/>, preserving the exact
    /// partition of participants across teams (Requirement 8.2, 8.3). Permitted only while the match
    /// is in <see cref="MatchState.Confirmed"/> or <see cref="MatchState.TeamsRolled"/>; otherwise an
    /// <see cref="MatchErrorCode.InvalidState"/> failure is returned and the teams are left
    /// unchanged. Validation, in order — each failure leaves the teams unchanged:
    /// <list type="bullet">
    ///   <item>the membership must be a current participant of the match, else a
    ///   <see cref="MatchErrorCode.NotAParticipant"/> failure is returned;</item>
    ///   <item>the target team must be one of the match's working teams, else a
    ///   <see cref="MatchErrorCode.ValidationFailed"/> failure is returned.</item>
    /// </list>
    /// A participant on no team yet, such as one who joined after the roll, is placed on the target
    /// team. Moving a participant to the team it is already on is a success that changes nothing.
    /// </summary>
    /// <param name="squadMembershipId">The identity of the participant to move.</param>
    /// <param name="toTeamId">The identity of the destination working team.</param>
    /// <returns>A success once moved, or a state/validation failure that leaves the teams unchanged.</returns>
    public Result MoveParticipant(Guid squadMembershipId, Guid toTeamId)
    {
        var guard = EnsureTeamsEditable();
        if (!guard.IsSuccess)
        {
            return guard;
        }

        if (_participants.All(p => p.SquadMembershipId != squadMembershipId))
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.NotAParticipant,
                $"Membership {squadMembershipId} is not a participant of this match."));
        }

        var target = _teams.FirstOrDefault(t => t.Id == toTeamId);
        if (target is null)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Team {toTeamId} is not a working team of this match."));
        }

        // A player who joined after the teams were rolled is on no team yet; moving them places them.
        var current = _teams.FirstOrDefault(t => t.Contains(squadMembershipId));
        if (current?.Id == target.Id)
        {
            return Result.Ok();
        }

        current?.RemoveParticipant(squadMembershipId);
        target.AddParticipant(squadMembershipId);
        return Result.Ok();
    }

    /// <summary>
    /// Sets the <see cref="MatchTeam.TeamName"/> of the working team identified by
    /// <paramref name="teamId"/> to <paramref name="teamName"/> (Requirement 8.3). Permitted only
    /// while the match is in <see cref="MatchState.Confirmed"/> or <see cref="MatchState.TeamsRolled"/>;
    /// otherwise an <see cref="MatchErrorCode.InvalidState"/> failure is returned and the teams are
    /// left unchanged. If no working team matches <paramref name="teamId"/>, a
    /// <see cref="MatchErrorCode.ValidationFailed"/> failure is returned. The name is stored as
    /// supplied; its trimmed length and case-insensitive uniqueness are validated at
    /// <see cref="Lock"/> (Requirement 8.5, 8.7).
    /// </summary>
    /// <param name="teamId">The identity of the working team to rename.</param>
    /// <param name="teamName">The new team name; trimming and validation are applied at lock.</param>
    /// <returns>A success once the name is set, or a state/validation failure that leaves the teams unchanged.</returns>
    public Result SetTeamName(Guid teamId, string teamName)
    {
        var guard = EnsureTeamsEditable();
        if (!guard.IsSuccess)
        {
            return guard;
        }

        var team = _teams.FirstOrDefault(t => t.Id == teamId);
        if (team is null)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Team {teamId} is not a working team of this match."));
        }

        team.SetName(teamName ?? string.Empty);
        return Result.Ok();
    }

    /// <summary>
    /// Marks the working team identified by <paramref name="teamId"/> as the single bib-wearing team,
    /// setting its <see cref="MatchTeam.BibFlag"/> to <see langword="true"/> and clearing every other
    /// team's flag, so exactly one team carries the flag (Requirement 8.3, 8.5). Permitted only while
    /// the match is in <see cref="MatchState.Confirmed"/> or <see cref="MatchState.TeamsRolled"/>;
    /// otherwise an <see cref="MatchErrorCode.InvalidState"/> failure is returned and the teams are
    /// left unchanged. If no working team matches <paramref name="teamId"/>, a
    /// <see cref="MatchErrorCode.ValidationFailed"/> failure is returned.
    /// </summary>
    /// <param name="teamId">The identity of the working team to flag as bib-wearing.</param>
    /// <returns>A success once the bib team is set, or a state/validation failure that leaves the teams unchanged.</returns>
    public Result SetBibTeam(Guid teamId)
    {
        var guard = EnsureTeamsEditable();
        if (!guard.IsSuccess)
        {
            return guard;
        }

        if (_teams.All(t => t.Id != teamId))
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Team {teamId} is not a working team of this match."));
        }

        foreach (var team in _teams)
        {
            team.SetBib(team.Id == teamId);
        }

        return Result.Ok();
    }

    /// <summary>
    /// Locks the match's working teams, transitioning <see cref="MatchState.Confirmed"/> (or
    /// re-locking from <see cref="MatchState.TeamsRolled"/>) → <see cref="MatchState.TeamsRolled"/>
    /// and capturing a fresh immutable <see cref="KickoffLineup"/> from the locked teams
    /// (Requirement 8.5, 9.3, 10.1). Validation, in order — each failure returns a
    /// <see cref="MatchErrorCode.ValidationFailed"/> error naming the unmet rule and leaves the
    /// <see cref="State"/> and all match data, including any previously captured lineup, unchanged
    /// (Requirement 8.7):
    /// <list type="bullet">
    ///   <item>at least two teams must be present;</item>
    ///   <item>each team's roster size must be 5..8 players inclusive, with uneven sizes such as 7v6
    ///   permitted (Requirement 8.5, 8.6);</item>
    ///   <item>exactly one team must carry a <see langword="true"/> bib flag (Requirement 8.5);</item>
    ///   <item>every team name must have a trimmed length of 1..50 characters (Requirement 8.5);</item>
    ///   <item>no two team names may be equal after trimming and case-insensitive comparison
    ///   (Requirement 8.7).</item>
    /// </list>
    /// On success each team's stored name is normalised to its trimmed form and the captured
    /// <see cref="KickoffLineup"/> mirrors the locked teams and rosters; a re-lock replaces any prior
    /// lineup (Requirement 9.3).
    /// </summary>
    /// <returns>A success once locked and the lineup is captured, or a state/validation failure that leaves the match unchanged.</returns>
    public Result Lock()
    {
        var guard = EnsureTeamsEditable();
        if (!guard.IsSuccess)
        {
            return guard;
        }

        if (_teams.Count < 2)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                "A match must have at least two teams to be locked."));
        }

        foreach (var team in _teams)
        {
            if (team.Roster.Count < TeamMinSize || team.Roster.Count > TeamMaxSize)
            {
                return Result.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    $"Each team must have {TeamMinSize} to {TeamMaxSize} players, but a team has {team.Roster.Count}."));
            }
        }

        // Someone who joined after the roll must be placed before the lineup is captured, or they
        // would be silently left out of it.
        if (_participants.Any(p => !_teams.Any(t => t.Contains(p.SquadMembershipId))))
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                "Put every player on a team before locking."));
        }

        var bibCount = _teams.Count(t => t.BibFlag);
        if (bibCount != 1)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Exactly one team must be flagged to wear bibs, but {bibCount} team(s) are flagged."));
        }

        var trimmedNames = new List<string>(_teams.Count);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var team in _teams)
        {
            var trimmed = (team.TeamName ?? string.Empty).Trim();
            if (trimmed.Length < TeamNameMinLength || trimmed.Length > TeamNameMaxLength)
            {
                return Result.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    $"Each team name must be {TeamNameMinLength} to {TeamNameMaxLength} characters after trimming."));
            }

            if (!seenNames.Add(trimmed))
            {
                return Result.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    $"Team names must be distinct; '{trimmed}' is used by more than one team."));
            }

            trimmedNames.Add(trimmed);
        }

        // All rules hold: normalise names to their trimmed form and capture the lineup.
        for (var i = 0; i < _teams.Count; i++)
        {
            _teams[i].SetName(trimmedNames[i]);
        }

        State = MatchState.TeamsRolled;
        KickoffLineup = PitchMate.Domain.Matches.KickoffLineup.Capture(_teams);
        return Result.Ok();
    }

    /// <summary>
    /// Unlocks the match's teams before kickoff, transitioning <see cref="MatchState.TeamsRolled"/> →
    /// <see cref="MatchState.Confirmed"/> and discarding the captured <see cref="KickoffLineup"/>, so
    /// players can be added or removed again before the teams are re-locked. The working teams, their
    /// names and the bib flag are kept, so a re-lock after a small change needs no re-roll. Nothing is
    /// lost: the lineup is only immutable once play starts, and a match that has started, finished or
    /// been cancelled cannot be unlocked.
    /// </summary>
    /// <returns>A success once unlocked, or an <see cref="MatchErrorCode.InvalidState"/> failure, leaving the match unchanged, when it is not locked.</returns>
    public Result Unlock()
    {
        var guard = EnsureState(MatchState.TeamsRolled);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        State = MatchState.Confirmed;
        KickoffLineup = null;
        return Result.Ok();
    }

    /// <summary>
    /// Shared guard for the team-editing operations (apply proposal, move, name, bib, lock). Asserts
    /// the match is in <see cref="MatchState.Confirmed"/> or <see cref="MatchState.TeamsRolled"/> — the
    /// two states in which teams may be rolled, adjusted, and (re-)locked (Requirement 8.1, 9.3). When
    /// it is not, returns an <see cref="MatchErrorCode.InvalidState"/> failure naming the required and
    /// current state and mutates nothing (Requirement 2.5).
    /// </summary>
    /// <returns>A success when teams may be edited; otherwise an <see cref="MatchErrorCode.InvalidState"/> failure.</returns>
    private Result EnsureTeamsEditable()
    {
        if (State != MatchState.Confirmed && State != MatchState.TeamsRolled)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                $"Match must be in {MatchState.Confirmed} or {MatchState.TeamsRolled} to edit teams, but is {State}."));
        }

        return Result.Ok();
    }

    /// <summary>
    /// The source states from which a match may be cancelled by an admin before play
    /// (Requirement 2.6): <see cref="MatchState.GatheringAvailability"/>,
    /// <see cref="MatchState.Confirmed"/>, and <see cref="MatchState.TeamsRolled"/>. The in-play and
    /// terminal states (<see cref="MatchState.InProgress"/>, <see cref="MatchState.Completed"/>,
    /// <see cref="MatchState.Cancelled"/>) are deliberately excluded (Requirement 2.7, 15.3).
    /// </summary>
    private static readonly IReadOnlySet<MatchState> CancellableStates = new HashSet<MatchState>
    {
        MatchState.GatheringAvailability,
        MatchState.Confirmed,
        MatchState.TeamsRolled
    };

    /// <summary>
    /// Starts the match, transitioning <see cref="MatchState.TeamsRolled"/> →
    /// <see cref="MatchState.InProgress"/> (Requirement 2.3). The transition is rejected with an
    /// <see cref="MatchErrorCode.InvalidState"/> error naming the required and current state when the
    /// match is in any other state, including the terminal <see cref="MatchState.Completed"/> and
    /// <see cref="MatchState.Cancelled"/> states (Requirement 11.1, 15.1, 15.3); on rejection
    /// <see cref="State"/> and all match data are left unchanged (Requirement 15.2).
    /// </summary>
    /// <param name="startedAtUtc">The kickoff instant, recorded as <see cref="StartedAt"/>.</param>
    /// <returns>A success once started, or an <see cref="MatchErrorCode.InvalidState"/> failure.</returns>
    public Result Start(DateTimeOffset startedAtUtc)
    {
        var guard = EnsureState(MatchState.TeamsRolled);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        StartedAt = startedAtUtc;
        State = MatchState.InProgress;
        return Result.Ok();
    }

    /// <summary>
    /// Undoes a kickoff made by mistake, transitioning <see cref="MatchState.InProgress"/> →
    /// <see cref="MatchState.TeamsRolled"/>. The teams stay locked and the captured
    /// <see cref="KickoffLineup"/> is kept; <see cref="StartedAt"/> is cleared, so starting again
    /// records a fresh kickoff instant. It is allowed only while nothing has been recorded for the
    /// match: a recorded result, or any live-tracking event (a corrected one included, because the
    /// event log is append-only and cannot be discarded), refuses it with
    /// <see cref="MatchErrorCode.PlayRecorded"/>. Every refusal leaves the match unchanged.
    /// </summary>
    /// <param name="hasLiveEvents">Whether the match's live-tracking event log holds any event.</param>
    /// <returns>A success once kickoff is undone, or an <see cref="MatchErrorCode.InvalidState"/> or <see cref="MatchErrorCode.PlayRecorded"/> failure.</returns>
    public Result UndoStart(bool hasLiveEvents)
    {
        var guard = EnsureState(MatchState.InProgress);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        if (RecordedResult is not null)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.PlayRecorded,
                "Kickoff cannot be undone because a result has been recorded for the match."));
        }

        if (hasLiveEvents)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.PlayRecorded,
                "Kickoff cannot be undone because live-tracking events have been recorded for the match."));
        }

        StartedAt = null;
        State = MatchState.TeamsRolled;
        return Result.Ok();
    }

    /// <summary>
    /// Records <paramref name="result"/> as the played match's outcome, storing each team's final
    /// score at the result's fidelity (Requirement 11.2, 11.3). Permitted only while the match is in
    /// <see cref="MatchState.InProgress"/>; from any other state an
    /// <see cref="MatchErrorCode.InvalidState"/> failure naming the required and current state is
    /// returned and no result is stored (Requirement 11.6). Validation, in order — each failure leaves
    /// <see cref="RecordedResult"/> unchanged:
    /// <list type="bullet">
    ///   <item>a <see cref="ResultFidelity.Rich"/> result is accepted only when
    ///   <paramref name="liveTrackingEnabled"/> is <see langword="true"/>; otherwise a
    ///   <see cref="MatchErrorCode.LiveTrackingDisabled"/> failure is returned (Requirement 11.4);</item>
    ///   <item>every supplied score must be a whole number from <see cref="MatchResult.MinScore"/> to
    ///   <see cref="MatchResult.MaxScore"/> inclusive — a negative or greater-than-99 score is rejected
    ///   with a <see cref="MatchErrorCode.ValidationFailed"/> failure identifying the offending score
    ///   (Requirement 11.7). A non-whole score is structurally unrepresentable because a score is an
    ///   <see cref="int"/>;</item>
    ///   <item>every score must reference one of the match's teams; a score for a team that is not one
    ///   of the match's teams is rejected identifying the offending score (Requirement 11.7);</item>
    ///   <item>no team may be scored more than once, and every one of the match's teams must have a
    ///   score — a missing score for any team is rejected identifying that team (Requirement 11.7).</item>
    /// </list>
    /// On success the supplied result is stored as <see cref="RecordedResult"/> and the match remains
    /// <see cref="MatchState.InProgress"/> (completion is a separate transition). Scores are keyed by the
    /// captured <see cref="KickoffLineup"/> teams' <see cref="KickoffTeam.TeamId"/>s — the teams that
    /// were locked and played, which the team sheet presents.
    /// </summary>
    /// <param name="result">The proposed result carrying the fidelity and each team's final score.</param>
    /// <param name="liveTrackingEnabled">Whether the match's squad has live match tracking enabled, gating a <see cref="ResultFidelity.Rich"/> result.</param>
    /// <returns>A success once the result is stored, or a state/validation/live-tracking failure that stores no result.</returns>
    public Result RecordResult(MatchResult result, bool liveTrackingEnabled)
    {
        ArgumentNullException.ThrowIfNull(result);

        var guard = EnsureState(MatchState.InProgress);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        if (result.Fidelity == ResultFidelity.Rich && !liveTrackingEnabled)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.LiveTrackingDisabled,
                "A rich result cannot be recorded because the squad does not have live match tracking enabled."));
        }

        // A result scores the locked teams: the captured lineup is what was played, and the working teams
        // may have been edited after the lock without a re-lock. InProgress always holds a lineup.
        var teamIds = KickoffLineup!.Teams.Select(t => t.TeamId).ToHashSet();
        var scored = new HashSet<Guid>();
        foreach (var score in result.TeamScores)
        {
            if (score.Score < MatchResult.MinScore || score.Score > MatchResult.MaxScore)
            {
                return Result.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    $"Score {score.Score} for team {score.TeamId} is invalid: each team score must be a whole number from {MatchResult.MinScore} to {MatchResult.MaxScore}."));
            }

            if (!teamIds.Contains(score.TeamId))
            {
                return Result.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    $"Score for team {score.TeamId} is invalid: it is not one of this match's teams."));
            }

            if (!scored.Add(score.TeamId))
            {
                return Result.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    $"Team {score.TeamId} has more than one score; each team must be scored exactly once."));
            }
        }

        var missing = teamIds.FirstOrDefault(id => !scored.Contains(id));
        if (missing != Guid.Empty || scored.Count != teamIds.Count)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"A final score is missing for team {missing}; every one of this match's teams must be scored."));
        }

        RecordedResult = result;
        return Result.Ok();
    }

    /// <summary>
    /// Derives the <see cref="MatchOutcome"/> that is fed to <see cref="IRatingEngine.UpdateRatings"/>
    /// at completion, built <em>solely</em> from the captured <see cref="KickoffLineup"/> — the match's
    /// single, immutable rating unit (Requirement 10.1, 10.4, 12.2). The outcome contains one ranked team
    /// per <see cref="KickoffTeam"/>, in the lineup's captured order, and each team carries one
    /// <see cref="PlayerInput"/> per roster membership in roster order; every kickoff participant appears
    /// in exactly one team and no participant absent from the lineup is included, so stats-only additions
    /// after lock (late arrivals, leavers, substitutions) never enter the update (Requirement 10.2, 10.4).
    /// <para>
    /// Teams are ranked by their recorded final score using standard competition ranking: a team's rank is
    /// one plus the number of teams with a strictly higher score, so a strictly higher score gives a
    /// strictly better (numerically lower) rank and teams with equal scores receive equal ranks — a draw
    /// (Requirement 11.2, 11.3, 12.3). Fidelity does not affect ranking: a <see cref="ResultFidelity.Basic"/>
    /// and a <see cref="ResultFidelity.Rich"/> result with the same scores yield the same ranks
    /// (Requirement 11.3, 11.5).
    /// </para>
    /// <para>
    /// Each kickoff team captured, at lock, the identity of the working team it was taken from, and a
    /// result's scores are keyed by those identities; the kickoff team's own <see cref="KickoffTeam.TeamId"/>
    /// therefore finds its <see cref="MatchResult"/> score, which sets the rank. Position is never used,
    /// because the working <see cref="Teams"/> carry no stored order. Player ratings are not held by the aggregate: the completion handler loads (or seeds) each
    /// participant's current rating and supplies them via <paramref name="ratingsByMembershipId"/>, keyed
    /// by squad-membership identity, so the produced <see cref="MatchOutcome"/> — and, preserving order,
    /// the engine's <see cref="MatchUpdate"/> output — maps back to memberships by the kickoff lineup's
    /// ordering (Requirement 12.1, 12.2).
    /// </para>
    /// Preconditions, each returning without producing an outcome:
    /// <list type="bullet">
    ///   <item>a <see cref="KickoffLineup"/> must have been captured, else an
    ///   <see cref="MatchErrorCode.InvalidState"/> failure is returned (Requirement 10.1);</item>
    ///   <item>a <see cref="RecordedResult"/> must be present, else a
    ///   <see cref="MatchErrorCode.ResultRequired"/> failure is returned (Requirement 12.5);</item>
    ///   <item>every kickoff participant must have a supplied rating, else a
    ///   <see cref="MatchErrorCode.ValidationFailed"/> failure identifying the missing membership is
    ///   returned.</item>
    /// </list>
    /// This method reads state only; it mutates nothing and applies no rating update itself — that is the
    /// completion handler's single <see cref="IRatingEngine.UpdateRatings"/> call (Requirement 10.1, 12.1).
    /// </summary>
    /// <param name="ratingsByMembershipId">
    /// The current rating (μ, σ) of each kickoff participant, keyed by squad-membership identity, supplied
    /// by the completion handler after loading or seeding ratings.
    /// </param>
    /// <returns>
    /// A success carrying the kickoff-derived <see cref="MatchOutcome"/>, or a state/result/validation
    /// failure that produces no outcome.
    /// </returns>
    public Result<MatchOutcome> DeriveOutcome(IReadOnlyDictionary<Guid, PlayerRating> ratingsByMembershipId)
    {
        ArgumentNullException.ThrowIfNull(ratingsByMembershipId);

        if (KickoffLineup is null)
        {
            return Result<MatchOutcome>.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                "Cannot derive a match outcome before a kickoff lineup has been captured at team lock."));
        }

        if (RecordedResult is null)
        {
            return Result<MatchOutcome>.Fail(new MatchError(
                MatchErrorCode.ResultRequired,
                "Cannot derive a match outcome before a result has been recorded for the match."));
        }

        var kickoffTeams = KickoffLineup.Teams;

        var scoresByTeamId = new Dictionary<Guid, int>(RecordedResult.TeamScores.Count);
        foreach (var teamScore in RecordedResult.TeamScores)
        {
            scoresByTeamId[teamScore.TeamId] = teamScore.Score;
        }

        var teamScores = new int[kickoffTeams.Count];
        for (var i = 0; i < kickoffTeams.Count; i++)
        {
            // Each kickoff team carries the identity it was scored by. The working teams are not used:
            // they have no stored order, so a reloaded match may list them differently from the lineup.
            if (!scoresByTeamId.TryGetValue(kickoffTeams[i].TeamId, out var score))
            {
                return Result<MatchOutcome>.Fail(new MatchError(
                    MatchErrorCode.ResultRequired,
                    $"The recorded result has no final score for team {kickoffTeams[i].TeamId}; the outcome cannot be derived."));
            }

            teamScores[i] = score;
        }

        var teams = new List<TeamResult>(kickoffTeams.Count);
        for (var i = 0; i < kickoffTeams.Count; i++)
        {
            var kickoffTeam = kickoffTeams[i];
            var players = new List<PlayerInput>(kickoffTeam.ParticipantMembershipIds.Count);
            foreach (var membershipId in kickoffTeam.ParticipantMembershipIds)
            {
                if (!ratingsByMembershipId.TryGetValue(membershipId, out var rating))
                {
                    return Result<MatchOutcome>.Fail(new MatchError(
                        MatchErrorCode.ValidationFailed,
                        $"No rating was supplied for kickoff participant {membershipId}; the outcome cannot be derived."));
                }

                players.Add(new PlayerInput(rating));
            }

            // Standard competition ranking: rank = 1 + number of teams with a strictly higher score.
            // Higher score => lower (better) rank; equal scores => equal ranks (a draw).
            var rank = 1 + teamScores.Count(other => other > teamScores[i]);
            teams.Add(new TeamResult(players, rank));
        }

        return Result<MatchOutcome>.Ok(new MatchOutcome(teams));
    }

    /// <summary>
    /// Completes the match, transitioning <see cref="MatchState.InProgress"/> →
    /// <see cref="MatchState.Completed"/> and stamping <paramref name="completedAtUtc"/> as the
    /// <see cref="CompletedAt"/> replay ordering key (Requirement 12.1, 12.4). The transition of match
    /// state is the sole responsibility captured here; deriving the outcome, applying the single
    /// <see cref="IRatingEngine.UpdateRatings"/> call, updating each membership rating, and writing one
    /// <see cref="RatingSnapshot"/> per participant are the completion handler's concern, performed in
    /// the same atomic transaction (Requirement 12.1, 10.1). This method never alters the captured
    /// <see cref="KickoffLineup"/> — the immutable rating unit (Requirement 10.1). Behaviour by state:
    /// <list type="bullet">
    ///   <item>an already-<see cref="MatchState.Completed"/> match is a success no-op: it applies no
    ///   further change, leaving <see cref="State"/>, <see cref="CompletedAt"/>, the recorded result,
    ///   and every other field exactly as the first completion left them, so a repeated request
    ///   returns the same recorded result (available via <see cref="RecordedResult"/>) and completes
    ///   at most once (Requirement 12.7, 10.5, 13.2, 13.3, 13.5);</item>
    ///   <item>a match not in <see cref="MatchState.InProgress"/> (and not already
    ///   <see cref="MatchState.Completed"/>) is rejected with an
    ///   <see cref="MatchErrorCode.InvalidState"/> failure naming the required and current state and
    ///   left unchanged (Requirement 12.8);</item>
    ///   <item>an <see cref="MatchState.InProgress"/> match with no <see cref="RecordedResult"/> is
    ///   rejected with a <see cref="MatchErrorCode.ResultRequired"/> failure and left in
    ///   <see cref="MatchState.InProgress"/> (Requirement 12.5).</item>
    /// </list>
    /// </summary>
    /// <param name="completedAtUtc">The instant to record as the match's completion time and replay ordering key.</param>
    /// <returns>A success once completed (or on an idempotent no-op), or a state/result-required failure that leaves the match unchanged.</returns>
    public Result Complete(DateTimeOffset completedAtUtc)
    {
        // Idempotent no-op: a match already completed changes nothing and reports success, so a
        // retried completion returns the originally recorded result and applies no second update.
        if (State == MatchState.Completed)
        {
            return Result.Ok();
        }

        var guard = EnsureState(MatchState.InProgress);
        if (!guard.IsSuccess)
        {
            return guard;
        }

        if (RecordedResult is null)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.ResultRequired,
                "Cannot complete the match before a result has been recorded."));
        }

        CompletedAt = completedAtUtc;
        State = MatchState.Completed;
        return Result.Ok();
    }

    /// <summary>
    /// Cancels the match, transitioning it to <see cref="MatchState.Cancelled"/> (Requirement 2.6).
    /// Cancellation is permitted only from <see cref="MatchState.GatheringAvailability"/>,
    /// <see cref="MatchState.Confirmed"/>, or <see cref="MatchState.TeamsRolled"/>; a request from any
    /// other state — including the in-play <see cref="MatchState.InProgress"/> state and the terminal
    /// <see cref="MatchState.Completed"/>/<see cref="MatchState.Cancelled"/> states — is rejected with
    /// an <see cref="MatchErrorCode.InvalidState"/> error naming the current state (Requirement 2.7,
    /// 11.1, 15.1, 15.3), leaving <see cref="State"/> and all match data unchanged (Requirement 15.2).
    /// </summary>
    /// <returns>A success once cancelled, or an <see cref="MatchErrorCode.InvalidState"/> failure.</returns>
    public Result Cancel()
    {
        if (!CancellableStates.Contains(State))
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                $"Match must be in {MatchState.GatheringAvailability}, {MatchState.Confirmed}, or {MatchState.TeamsRolled} to be cancelled, but is {State}."));
        }

        State = MatchState.Cancelled;
        return Result.Ok();
    }

    /// <summary>
    /// Sets, updates, or clears the optional cost configuration for this match. Permitted in every
    /// lifecycle state except <see cref="MatchState.Cancelled"/> so organisers can record or adjust
    /// fees without affecting sporting immutability. Clearing the cost to <see langword="null"/> or
    /// <c>0</c> removes payment notes and resets all participant payment statuses to unpaid.
    /// </summary>
    /// <param name="totalCost">The new total cost, or <see langword="null"/> / <c>0</c> to mark the match free.</param>
    /// <param name="currency">The currency code (defaults to <see cref="CurrencyCode.GBP"/> when omitted).</param>
    /// <param name="paymentNotes">Optional plain-text payment instructions (cleared when the match is free).</param>
    public Result UpdateCost(decimal? totalCost, CurrencyCode? currency, string? paymentNotes)
    {
        if (State == MatchState.Cancelled)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                $"Cannot update match cost when match is {State}."));
        }

        Result<MatchCost?> costResult = ValidateCostConfiguration(totalCost, currency, paymentNotes);
        if (!costResult.IsSuccess)
        {
            return Result.Fail(costResult.Error!);
        }

        MatchCost? cost = costResult.Value;
        if (cost is null)
        {
            TotalCost = null;
            Currency = CurrencyCode.GBP;
            PaymentNotes = null;

            foreach (MatchParticipant participant in _participants)
            {
                participant.SetPaid(isPaid: false, paidAt: null);
            }

            return Result.Ok();
        }

        TotalCost = cost.TotalAmount;
        Currency = cost.Currency;
        PaymentNotes = cost.PaymentNotes;
        return Result.Ok();
    }

    /// <summary>
    /// Manually marks a participating squad membership as paid or unpaid. Permitted in
    /// <see cref="MatchState.Confirmed"/>, <see cref="MatchState.TeamsRolled"/>,
    /// <see cref="MatchState.InProgress"/>, and <see cref="MatchState.Completed"/> when the match has
    /// a configured cost. Repeating the same status is an idempotent no-op.
    /// </summary>
    /// <param name="squadMembershipId">The participating membership to update.</param>
    /// <param name="isPaid"><see langword="true"/> to mark paid; <see langword="false"/> to mark unpaid.</param>
    /// <param name="nowUtc">The current UTC instant stamped when marking paid.</param>
    public Result SetParticipantPaymentStatus(Guid squadMembershipId, bool isPaid, DateTimeOffset nowUtc)
    {
        if (State is MatchState.GatheringAvailability or MatchState.Cancelled)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                $"Cannot update payment status when match is {State}."));
        }

        if (TotalCost is null)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                "Cannot update payment status for a match without a cost."));
        }

        MatchParticipant? participant = _participants.Find(p => p.SquadMembershipId == squadMembershipId);
        if (participant is null)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.NotAParticipant,
                "The specified membership is not a participant of this match."));
        }

        if (participant.IsPaid == isPaid)
        {
            return Result.Ok();
        }

        participant.SetPaid(isPaid, nowUtc);
        return Result.Ok();
    }

    private static Result<MatchCost?> ValidateCostConfiguration(
        decimal? totalCost,
        CurrencyCode? currency,
        string? paymentNotes)
    {
        if (totalCost is < 0m)
        {
            return Result<MatchCost?>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Match cost must be greater than 0 and at most {MatchCost.MaxAmount:0.00}."));
        }

        if (totalCost is null or 0m)
        {
            if (currency.HasValue && !Enum.IsDefined(currency.Value))
            {
                return Result<MatchCost?>.Fail(new MatchError(
                    MatchErrorCode.ValidationFailed,
                    "Match currency is not supported."));
            }

            return Result<MatchCost?>.Ok(null);
        }

        Result<MatchCost> created = MatchCost.Create(totalCost.Value, currency ?? CurrencyCode.GBP, paymentNotes);
        return created.IsSuccess
            ? Result<MatchCost?>.Ok(created.Value)
            : Result<MatchCost?>.Fail(created.Error!);
    }

    /// <summary>
    /// Shared lifecycle guard reused by the forward state transitions (Requirement 15.1). Asserts the
    /// match is in <paramref name="required"/>; when it is not, returns an
    /// <see cref="MatchErrorCode.InvalidState"/> failure naming both the required and current state and
    /// leaves <see cref="State"/> and all match data unchanged (Requirement 15.2, 15.3). The check is
    /// pure — it mutates nothing on either the success or failure path.
    /// </summary>
    /// <param name="required">The single state the operation demands as its source.</param>
    /// <returns>A success when <see cref="State"/> equals <paramref name="required"/>; otherwise an <see cref="MatchErrorCode.InvalidState"/> failure.</returns>
    private Result EnsureState(MatchState required)
    {
        if (State != required)
        {
            return Result.Fail(new MatchError(
                MatchErrorCode.InvalidState,
                $"Match must be in {required} for this operation, but is {State}."));
        }

        return Result.Ok();
    }
}

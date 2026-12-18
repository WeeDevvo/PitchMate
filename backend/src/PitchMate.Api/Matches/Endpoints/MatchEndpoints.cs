using System.Security.Claims;
using PitchMate.Api.Auth.Endpoints;
using PitchMate.Application.Matches.Abstractions;
using PitchMate.Application.Matches.UseCases;
using PitchMate.Domain.Matches;

namespace PitchMate.Api.Matches.Endpoints;

/// <summary>
/// Maps the minimal-API match-lifecycle endpoints (Requirement 16.4). Every endpoint is a thin
/// adapter: it binds the request, resolves the acting user from the access token's subject claim
/// (never a body value, Requirement 14.4), delegates the whole decision to an Application use-case
/// handler, and translates the returned <see cref="Result"/>/<see cref="Result{T}"/> to an HTTP
/// result through the single <see cref="MatchErrorResults"/> seam — so the Api holds no
/// match-lifecycle logic itself.
/// <para>
/// The squad-organising and availability actions are grouped under
/// <c>/squads/{squadId:guid}/matches</c> (create, availability submit/clear/tally, confirm, and
/// participant management); the per-match lifecycle actions are grouped under
/// <c>/matches/{matchId:guid}</c> (team rolling/locking, the team sheet, start, record result,
/// complete, and cancel). Match completion is addressed by a client-generated GUID v7 match id in the
/// route, so a retried completion carries the same identity (Requirement 13.1).
/// </para>
/// <para>
/// Every endpoint requires an authenticated caller; unauthenticated requests are rejected with
/// <c>401</c> by the JWT bearer middleware before any handler runs. Authorisation and
/// existence-concealment are decided inside the handlers and mapped at the edge: existence-sensitive
/// reads (the availability tally and the team sheet) report an authorisation failure as <c>404</c> so
/// a non-member cannot learn whether the match exists (Requirement 14.4).
/// </para>
/// </summary>
public static class MatchEndpoints
{
    /// <summary>
    /// Maps every match-lifecycle endpoint onto <paramref name="endpoints"/>, across the
    /// <c>/squads/{squadId:guid}/matches</c> and <c>/matches/{matchId:guid}</c> route groups.
    /// </summary>
    /// <param name="endpoints">The route builder to map the endpoints onto.</param>
    public static void MapMatchEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        RouteGroupBuilder squadScoped =
            endpoints.MapGroup("/squads/{squadId:guid}/matches").WithTags("Matches");
        MapListEndpoints(squadScoped);
        MapDraftEndpoints(squadScoped);
        MapAvailabilityEndpoints(squadScoped);
        MapConfirmationEndpoints(squadScoped);
        MapParticipantEndpoints(squadScoped);

        RouteGroupBuilder matchScoped = endpoints.MapGroup("/matches/{matchId:guid}").WithTags("Matches");
        MapDetailEndpoints(matchScoped);
        MapTeamEndpoints(matchScoped);
        MapPlayEndpoints(matchScoped);
        MapCostEndpoints(matchScoped);
    }

    /// <summary>
    /// Maps the match detail read, <c>GET /matches/{matchId}</c>, and the working-teams read,
    /// <c>GET /matches/{matchId}/teams</c>, onto the match-scoped group
    /// (match-read-models Requirement 2.1). A <b>genuinely new path</b>: <c>matchId</c> is its only
    /// declared path parameter, and the squad is resolved from the match by
    /// <see cref="GetMatchDetailHandler"/>, never from the request.
    /// <para>
    /// The lambda binds, resolves the caller, invokes the handler and translates through the
    /// <see cref="MatchErrorResults"/> seam with existence concealed — nothing else (Requirement 11.4).
    /// A malformed <c>matchId</c> fails the <c>:guid</c> route constraint and is answered <c>404</c> by
    /// routing before this runs (Requirement 2.14).
    /// </para>
    /// </summary>
    private static void MapDetailEndpoints(RouteGroupBuilder group)
    {
        group.MapGet("/", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            GetMatchDetailHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(
                await handler.HandleAsync(new GetMatchDetailCommand(userId, matchId), ct),
                concealExistence: true);
        })
            .RequireAuthorization()
            .WithName("GetMatchDetail")
            // Existence-sensitive, as the list read and the team sheet are: the refusal is the
            // argument-free concealed 404, byte-identical to theirs (Requirements 5.6, 5.7).
            .Produces<MatchDetail>(StatusCodes.Status200OK)
            .WithMatchConcealedProblemResponses();

        // Read the working teams — organisers only, refused as the same concealed 404 a non-member
        // gets, so a refusal discloses neither the match nor the caller's role (match-read-models
        // Requirements 4.1, 5.2, 5.8). The prediction is the handler's: this lambda invokes no rating
        // engine member (Requirement 11.10).
        group.MapGet("/teams", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            GetWorkingTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(
                await handler.HandleAsync(new GetWorkingTeamsCommand(userId, matchId), ct),
                concealExistence: true);
        })
            .RequireAuthorization()
            .WithName("GetWorkingTeams")
            .Produces<WorkingTeamsView>(StatusCodes.Status200OK)
            .WithMatchConcealedProblemResponses();
    }

    /// <summary>
    /// Maps the squad match list read onto the squad-scoped group (match-read-models Requirement 1.1).
    /// <para>
    /// This is a <b>new method on an existing path</b>, not a new path: the group already carries
    /// <c>CreateMatchDraft</c> on <c>POST /squads/{squadId:guid}/matches</c>, so the read is the
    /// <c>GET</c> of the same collection resource and binds <c>squadId</c> exactly as the <c>POST</c>
    /// does (Requirement 12.1).
    /// </para>
    /// <para>
    /// The lambda does exactly four things — resolve the caller from the access token's subject, build
    /// the command, invoke the handler, translate the result through the single
    /// <see cref="MatchErrorResults"/> seam. There is <b>no</b> authorisation decision, aggregation,
    /// ordering, truncation, projection or prediction here: the gate belongs to
    /// <see cref="GetMatchListHandler"/> and the order, bound and projection belong to the query source
    /// (Requirement 11.4).
    /// </para>
    /// </summary>
    private static void MapListEndpoints(RouteGroupBuilder group)
    {
        // Read the squad's bounded, ordered match list — gated to active members of the squad named in
        // the path; existence concealed otherwise (Requirements 1.1, 5.3, 5.6, 5.7).
        group.MapGet("/", static async (
            Guid squadId,
            ClaimsPrincipal principal,
            GetMatchListHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(
                await handler.HandleAsync(new GetMatchListCommand(userId, squadId), ct),
                concealExistence: true);
        })
            .RequireAuthorization()
            .WithName("ListSquadMatches")
            // Existence-sensitive, as the availability tally and the team sheet are: the authorisation
            // failure is reported through the argument-free MatchErrorResults.Concealed() 404, so this
            // read's refusal body is byte-identical to theirs and discloses neither the squad's
            // existence nor the caller's membership state (Requirements 5.6, 5.7, 12.2).
            .Produces<MatchList>(StatusCodes.Status200OK)
            .WithMatchConcealedProblemResponses();
    }

    /// <summary>Maps draft creation under the squad-scoped group (Requirement 1, 13.1).</summary>
    private static void MapDraftEndpoints(RouteGroupBuilder group)
    {
        // Create a match draft for the squad; the creating admin is resolved from the token. A
        // client-supplied GUID v7 id is retained for idempotent creation (Requirement 1.1, 13.1).
        group.MapPost("/", static async (
            Guid squadId,
            CreateMatchDraftRequest request,
            ClaimsPrincipal principal,
            CreateMatchDraftHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new CreateMatchDraftCommand(
                userId,
                squadId,
                request.Location ?? string.Empty,
                request.CandidateDays ?? [],
                request.MatchId,
                request.TotalCost,
                request.Currency,
                request.PaymentNotes);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("CreateMatchDraft")
            .Produces<CreateMatchDraftResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();
    }

    /// <summary>Maps availability submit/clear/tally under the squad-scoped group (Requirements 4, 5).</summary>
    private static void MapAvailabilityEndpoints(RouteGroupBuilder group)
    {
        // Submit or replace the acting member's availability response (Requirement 4.1, 4.2).
        group.MapPut("/{matchId:guid}/availability", static async (
            Guid squadId,
            Guid matchId,
            SubmitAvailabilityRequest request,
            ClaimsPrincipal principal,
            SubmitAvailabilityResponseHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new SubmitAvailabilityResponseCommand(userId, squadId, matchId, request.MarkedDays ?? []);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("SubmitAvailabilityResponse")
            // Declares the Application response contract, not the AvailabilityResponse persistence
            // entity: the entity put its BaseEntity-declared audit and soft-delete members on the
            // wire (Requirements 8.1, 8.3, 8.5).
            .Produces<SubmitAvailabilityResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Clear the acting member's own availability response (Requirement 4.3).
        group.MapDelete("/{matchId:guid}/availability", static async (
            Guid squadId,
            Guid matchId,
            ClaimsPrincipal principal,
            ClearAvailabilityResponseHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(
                await handler.HandleAsync(new ClearAvailabilityResponseCommand(userId, squadId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("ClearAvailabilityResponse")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // An owner or admin marks the days a guest can play, on the guest's behalf: guests have no
        // account to respond with.
        group.MapPut("/{matchId:guid}/guest-availability/{membershipId:guid}", static async (
            Guid squadId,
            Guid matchId,
            Guid membershipId,
            SubmitAvailabilityRequest request,
            ClaimsPrincipal principal,
            SetGuestAvailabilityHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new SetGuestAvailabilityCommand(userId, squadId, matchId, membershipId, request.MarkedDays ?? []);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("SetGuestAvailability")
            .Produces<SubmitAvailabilityResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // An owner or admin clears what was marked for a guest.
        group.MapDelete("/{matchId:guid}/guest-availability/{membershipId:guid}", static async (
            Guid squadId,
            Guid matchId,
            Guid membershipId,
            ClaimsPrincipal principal,
            ClearGuestAvailabilityHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(
                new ClearGuestAvailabilityCommand(userId, squadId, matchId, membershipId), ct));
        })
            .RequireAuthorization()
            .WithName("ClearGuestAvailability")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // Read the availability tally — gated to active members; existence concealed otherwise
        // (Requirement 5.1, 5.5, 5.6, 5.7).
        group.MapGet("/{matchId:guid}/availability/tally", static async (
            Guid squadId,
            Guid matchId,
            ClaimsPrincipal principal,
            GetAvailabilityTallyHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(
                await handler.HandleAsync(new GetAvailabilityTallyCommand(userId, squadId, matchId), ct),
                concealExistence: true);
        })
            .RequireAuthorization()
            .WithName("GetAvailabilityTally")
            // Existence-sensitive: the seam is called with concealExistence, so an authorisation
            // failure is reported as 404 and no 403 is declared (Requirements 2.3, 5.3).
            .Produces<AvailabilityTally>(StatusCodes.Status200OK)
            .WithMatchConcealedProblemResponses();
    }

    /// <summary>Maps confirmation under the squad-scoped group (Requirement 6).</summary>
    private static void MapConfirmationEndpoints(RouteGroupBuilder group)
    {
        // Confirm the match on one of its candidate days (Requirement 6.1).
        group.MapPost("/{matchId:guid}/confirm", static async (
            Guid squadId,
            Guid matchId,
            ConfirmMatchRequest request,
            ClaimsPrincipal principal,
            ConfirmMatchHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new ConfirmMatchCommand(userId, squadId, matchId, request.Day);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("ConfirmMatch")
            .Produces<ConfirmMatchResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();
    }

    /// <summary>Maps participant add/remove under the squad-scoped group (Requirement 7).</summary>
    private static void MapParticipantEndpoints(RouteGroupBuilder group)
    {
        // An organiser adds any active member or guest to a confirmed match (Requirement 7.1).
        group.MapPost("/{matchId:guid}/participants", static async (
            Guid squadId,
            Guid matchId,
            AddParticipantRequest request,
            ClaimsPrincipal principal,
            AddParticipantHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new AddParticipantCommand(userId, squadId, matchId, request.MembershipId);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("AddParticipant")
            .Produces<AddParticipantResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Remove a registered or guest participant from a confirmed match (Requirement 7.2).
        group.MapDelete("/{matchId:guid}/participants/{membershipId:guid}", static async (
            Guid squadId,
            Guid matchId,
            Guid membershipId,
            ClaimsPrincipal principal,
            RemoveParticipantHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new RemoveParticipantCommand(userId, squadId, matchId, membershipId);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("RemoveParticipant")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // A member joins a confirmed match themselves, whether or not they marked its day.
        group.MapPost("/{matchId:guid}/participants/me", static async (
            Guid squadId,
            Guid matchId,
            ClaimsPrincipal principal,
            JoinMatchHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new JoinMatchCommand(userId, squadId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("JoinMatch")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // A member leaves a confirmed match they are playing in.
        group.MapDelete("/{matchId:guid}/participants/me", static async (
            Guid squadId,
            Guid matchId,
            ClaimsPrincipal principal,
            LeaveMatchHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new LeaveMatchCommand(userId, squadId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("LeaveMatch")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();
    }

    /// <summary>Maps team proposal, adjustment, and locking under the match-scoped group (Requirement 8).</summary>
    private static void MapTeamEndpoints(RouteGroupBuilder group)
    {
        // Request a balanced two-team proposal without changing state (Requirement 8.1).
        group.MapPost("/teams/proposal", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            ProposeTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new ProposeTeamsCommand(userId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("ProposeTeams")
            .Produces<TeamProposal>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Move a participant between working teams (Requirement 8.3).
        group.MapPost("/teams/moves", static async (
            Guid matchId,
            MoveParticipantRequest request,
            ClaimsPrincipal principal,
            AdjustTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new AdjustTeamsCommand(
                userId, matchId, new TeamAdjustment.MoveParticipant(request.SquadMembershipId, request.ToTeamId));
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("MoveParticipant")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // Re-roll a fresh balanced assignment onto the working teams (Requirement 8.3).
        group.MapPost("/teams/reroll", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            AdjustTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new AdjustTeamsCommand(userId, matchId, new TeamAdjustment.ReRoll());
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("ReRollTeams")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // Set a working team's name; a blank name draws a generated one (Requirement 8.3, 8.4).
        group.MapPut("/teams/{teamId:guid}/name", static async (
            Guid matchId,
            Guid teamId,
            SetTeamNameRequest request,
            ClaimsPrincipal principal,
            AdjustTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new AdjustTeamsCommand(
                userId, matchId, new TeamAdjustment.SetTeamName(teamId, request.TeamName));
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("SetTeamName")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // Choose the single bib-wearing working team, clearing the others (Requirement 8.3).
        group.MapPut("/teams/{teamId:guid}/bib", static async (
            Guid matchId,
            Guid teamId,
            ClaimsPrincipal principal,
            AdjustTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new AdjustTeamsCommand(userId, matchId, new TeamAdjustment.SetBibTeam(teamId));
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("SetBibTeam")
            .Produces(StatusCodes.Status204NoContent)
            .WithMatchProblemResponses();

        // Lock the working teams, capturing the immutable kickoff lineup (Requirement 8.5, 8.6, 8.7).
        group.MapPost("/teams/lock", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            LockTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new LockTeamsCommand(userId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("LockTeams")
            .Produces<LockTeamsResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Unlock the teams before kickoff, so players can be added or removed and the teams re-locked —
        // organiser-only, under the same uniform authorisation failure as the lock.
        group.MapPost("/teams/unlock", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            UnlockTeamsHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new UnlockTeamsCommand(userId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("UnlockTeams")
            .Produces<UnlockTeamsResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Read the team sheet — gated to active members; existence concealed otherwise
        // (Requirement 9.1, 9.2, 9.4, 9.5).
        group.MapGet("/team-sheet", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            GetTeamSheetHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(
                await handler.HandleAsync(new GetTeamSheetCommand(userId, matchId), ct),
                concealExistence: true);
        })
            .RequireAuthorization()
            .WithName("GetTeamSheet")
            // Existence-sensitive, as the availability tally is: 404 in place of 403
            // (Requirements 2.3, 5.3).
            .Produces<TeamSheet>(StatusCodes.Status200OK)
            .WithMatchConcealedProblemResponses();
    }

    /// <summary>Maps start, record-result, complete, and cancel under the match-scoped group (Requirements 11, 12, 13, 15).</summary>
    private static void MapPlayEndpoints(RouteGroupBuilder group)
    {
        // Start the match, transitioning TeamsRolled → InProgress (Requirement 11.1).
        group.MapPost("/start", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            StartMatchHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new StartMatchCommand(userId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("StartMatch")
            .Produces<StartMatchResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Undo a kickoff made by mistake, back to locked teams, while nothing has been recorded for the
        // match — organiser-only, under the same uniform authorisation failure as the start.
        group.MapPost("/undo-start", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            UndoMatchStartHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new UndoMatchStartCommand(userId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("UndoMatchStart")
            .Produces<UndoMatchStartResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Record the played match's result at Basic or (feature-gated) Rich fidelity (Requirement 11).
        group.MapPost("/result", static async (
            Guid matchId,
            RecordResultRequest request,
            ClaimsPrincipal principal,
            RecordResultHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new RecordResultCommand(userId, matchId, request.Fidelity, request.TeamScores ?? []);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("RecordResult")
            .Produces<RecordResultResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Complete the in-progress match, applying its single rating update. The client-generated
        // match id in the route makes a retried completion idempotent (Requirement 12, 13.1).
        group.MapPost("/complete", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            CompleteMatchHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new CompleteMatchCommand(userId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("CompleteMatch")
            .Produces<CompleteMatchResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        // Cancel the match before play; allowed only before InProgress (Requirement 15).
        group.MapPost("/cancel", static async (
            Guid matchId,
            ClaimsPrincipal principal,
            CancelMatchHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            return ToHttpResult(await handler.HandleAsync(new CancelMatchCommand(userId, matchId), ct));
        })
            .RequireAuthorization()
            .WithName("CancelMatch")
            .Produces<CancelMatchResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();
    }

    /// <summary>Maps optional in-app match cost editing and manual payment tracking endpoints.</summary>
    private static void MapCostEndpoints(RouteGroupBuilder group)
    {
        group.MapPut("/cost", static async (
            Guid matchId,
            UpdateMatchCostRequest request,
            ClaimsPrincipal principal,
            UpdateMatchCostHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new UpdateMatchCostCommand(
                userId, matchId, request.TotalCost, request.Currency, request.PaymentNotes);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("UpdateMatchCost")
            .Produces<UpdateMatchCostResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();

        group.MapPut("/participants/{membershipId:guid}/payment", static async (
            Guid matchId,
            Guid membershipId,
            SetParticipantPaymentStatusRequest request,
            ClaimsPrincipal principal,
            SetParticipantPaymentStatusHandler handler,
            CancellationToken ct) =>
        {
            if (CallerIdentity.ResolveUserId(principal) is not { } userId)
            {
                return MatchErrorResults.Unauthenticated();
            }

            var command = new SetParticipantPaymentStatusCommand(
                userId, matchId, membershipId, request.IsPaid);
            return ToHttpResult(await handler.HandleAsync(command, ct));
        })
            .RequireAuthorization()
            .WithName("SetParticipantPaymentStatus")
            .Produces<SetParticipantPaymentStatusResult>(StatusCodes.Status200OK)
            .WithMatchProblemResponses();
    }

    /// <summary>
    /// Translates a valueless use-case <see cref="Result"/> to <c>204 No Content</c> on success or a
    /// mapped problem result on failure.
    /// </summary>
    private static IResult ToHttpResult(Result result) =>
        result.IsSuccess ? TypedResults.NoContent() : MatchErrorResults.ToHttpResult(result.Error!);

    /// <summary>
    /// Translates a value-bearing use-case <see cref="Result{T}"/> to <c>200 OK</c> carrying the value
    /// on success or a mapped problem result on failure. <paramref name="concealExistence"/> is passed
    /// through so existence-sensitive reads mask an authorisation failure as <c>404</c>
    /// (Requirement 14.4).
    /// </summary>
    private static IResult ToHttpResult<T>(Result<T> result, bool concealExistence = false) =>
        result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : MatchErrorResults.ToHttpResult(result.Error!, concealExistence);
}

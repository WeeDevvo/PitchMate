namespace PitchMate.Api.Matches.Endpoints;

/// <summary>
/// Request body for manually marking a match participant as paid or unpaid.
/// </summary>
public sealed record SetParticipantPaymentStatusRequest(bool IsPaid);

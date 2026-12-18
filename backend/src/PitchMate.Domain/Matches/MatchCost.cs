namespace PitchMate.Domain.Matches;

/// <summary>
/// Validated optional cost configuration for a match (total pitch fee, currency, and plain-text
/// organiser payment notes). Used purely for in-app transparency and manual payment reconciliation.
/// </summary>
public sealed record MatchCost
{
    /// <summary>Maximum allowed total match cost.</summary>
    public const decimal MaxAmount = 10_000.00m;

    /// <summary>Maximum trimmed character length of optional organiser payment notes.</summary>
    public const int PaymentNotesMaxLength = 500;

    private MatchCost(decimal totalAmount, CurrencyCode currency, string? paymentNotes)
    {
        TotalAmount = totalAmount;
        Currency = currency;
        PaymentNotes = paymentNotes;
    }

    /// <summary>The total match cost (strictly positive, at most two decimal places).</summary>
    public decimal TotalAmount { get; }

    /// <summary>The currency of <see cref="TotalAmount"/>.</summary>
    public CurrencyCode Currency { get; }

    /// <summary>Optional trimmed plain-text payment notes supplied by the organiser, or <see langword="null"/>.</summary>
    public string? PaymentNotes { get; }

    /// <summary>
    /// Validates and constructs a <see cref="MatchCost"/>. Rejects non-positive amounts, amounts above
    /// <see cref="MaxAmount"/>, values with more than two decimal places, undefined currencies, and
    /// notes exceeding <see cref="PaymentNotesMaxLength"/> characters after trimming.
    /// </summary>
    public static Result<MatchCost> Create(decimal totalAmount, CurrencyCode currency, string? paymentNotes)
    {
        if (totalAmount <= 0m || totalAmount > MaxAmount)
        {
            return Result<MatchCost>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Match cost must be greater than 0 and at most {MaxAmount:0.00}."));
        }

        if (decimal.Round(totalAmount, 2) != totalAmount)
        {
            return Result<MatchCost>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                "Match cost must have at most 2 decimal places."));
        }

        if (!Enum.IsDefined(currency))
        {
            return Result<MatchCost>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                "Match currency is not supported."));
        }

        string? trimmedNotes = string.IsNullOrWhiteSpace(paymentNotes) ? null : paymentNotes.Trim();
        if (trimmedNotes is not null && trimmedNotes.Length > PaymentNotesMaxLength)
        {
            return Result<MatchCost>.Fail(new MatchError(
                MatchErrorCode.ValidationFailed,
                $"Payment notes must be at most {PaymentNotesMaxLength} characters after trimming."));
        }

        return Result<MatchCost>.Ok(new MatchCost(totalAmount, currency, trimmedNotes));
    }
}

namespace PitchMate.Domain.Matches;

/// <summary>
/// Validated optional cost configuration for a match (total pitch fee and currency).
/// Used purely for in-app transparency and manual payment reconciliation.
/// </summary>
public sealed record MatchCost
{
    /// <summary>Maximum allowed total match cost.</summary>
    public const decimal MaxAmount = 10_000.00m;

    private MatchCost(decimal totalAmount, CurrencyCode currency)
    {
        TotalAmount = totalAmount;
        Currency = currency;
    }

    /// <summary>The total match cost (strictly positive, at most two decimal places).</summary>
    public decimal TotalAmount { get; }

    /// <summary>The currency of <see cref="TotalAmount"/>.</summary>
    public CurrencyCode Currency { get; }

    /// <summary>
    /// Validates and constructs a <see cref="MatchCost"/>. Rejects non-positive amounts, amounts above
    /// <see cref="MaxAmount"/>, values with more than two decimal places, and undefined currencies.
    /// </summary>
    public static Result<MatchCost> Create(decimal totalAmount, CurrencyCode currency)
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

        return Result<MatchCost>.Ok(new MatchCost(totalAmount, currency));
    }
}

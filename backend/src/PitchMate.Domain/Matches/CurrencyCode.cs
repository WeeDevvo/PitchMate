namespace PitchMate.Domain.Matches;

/// <summary>
/// Supported currencies for optional in-app match cost tracking.
/// PitchMate does not process payments; currency is used solely for display and cost-split rounding.
/// </summary>
public enum CurrencyCode
{
    /// <summary>British Pound Sterling (default).</summary>
    GBP = 1,

    /// <summary>Euro.</summary>
    EUR = 2,

    /// <summary>United States Dollar.</summary>
    USD = 3,
}

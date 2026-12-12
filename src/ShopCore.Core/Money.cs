namespace ShopCore.Core;

/// <summary>
/// Money is always integer cents. Floating point never touches a price:
/// a quote that is off by a cent because of binary rounding is a bug a
/// customer can see, so every multiplication that can produce a fraction
/// goes through <see cref="PercentOf"/> with one documented rounding rule
/// (half-up, away from zero).
/// </summary>
public static class Money
{
    /// <summary>Returns <paramref name="basisPoints"/>/10000 of a cent amount, rounded half-up.</summary>
    public static long PercentOf(long cents, int basisPoints)
    {
        if (cents < 0) throw new ArgumentOutOfRangeException(nameof(cents), "amounts are never negative here");
        if (basisPoints < 0) throw new ArgumentOutOfRangeException(nameof(basisPoints));
        // (cents * bps + 5000) / 10000, in long arithmetic: exact for any
        // realistic cart (overflow needs a ~$9 quadrillion line total).
        return (cents * basisPoints + 5_000) / 10_000;
    }

    public static string Format(long cents)
    {
        var sign = cents < 0 ? "-" : "";
        var abs = Math.Abs(cents);
        return $"{sign}${abs / 100}.{abs % 100:D2}";
    }

    /// <summary>Parses "12", "12.3" or "12.34" into cents. Rejects anything else.</summary>
    public static long Parse(string text)
    {
        var parts = text.Trim().TrimStart('$').Split('.');
        if (parts.Length > 2 || parts[0].Length == 0 || !parts[0].All(char.IsDigit))
            throw new FormatException($"not a price: '{text}'");
        var dollars = long.Parse(parts[0]);
        var cents = 0L;
        if (parts.Length == 2)
        {
            if (parts[1].Length is < 1 or > 2 || !parts[1].All(char.IsDigit))
                throw new FormatException($"not a price: '{text}'");
            cents = long.Parse(parts[1].PadRight(2, '0'));
        }
        return dollars * 100 + cents;
    }
}

using System.Globalization;

namespace BankOps.Shared.Kernel.Primitives;

/// <summary>
/// Para tutari + para birimi. Farkli para birimleri toplanamaz (domain kurali).
/// Tutar her zaman 2 ondalik basamaga (banker's rounding degil, MidpointRounding.ToEven degil,
/// bilincli olarak AwayFromZero) yuvarlanir — bkz. KARAR NOTU.
/// </summary>
public sealed class Money : ValueObject, IComparable<Money>
{
    public const string DefaultCurrency = "TRY";
    public const int Scale = 2;

    private Money(decimal amount, string currency)
    {
        Amount = decimal.Round(amount, Scale, MidpointRounding.AwayFromZero);
        Currency = currency;
    }

    public decimal Amount { get; }

    public string Currency { get; }

    public static Money Zero(string currency = DefaultCurrency) => new(0m, Normalize(currency));

    public static Money Of(decimal amount, string currency = DefaultCurrency) => new(amount, Normalize(currency));

    /// <summary>Pozitif tutar zorunlulugu olan yerlerde (yatirma/cekme/transfer) kullanilir.</summary>
    public static Money Positive(decimal amount, string currency = DefaultCurrency)
    {
        if (amount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "Tutar sifirdan buyuk olmalidir.");
        return new Money(amount, Normalize(currency));
    }

    public bool IsZero => Amount == 0m;

    public bool IsNegative => Amount < 0m;

    public bool IsPositive => Amount > 0m;

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(Amount + other.Amount, Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(Amount - other.Amount, Currency);
    }

    public Money Multiply(decimal factor) => new(Amount * factor, Currency);

    public Money Negate() => new(-Amount, Currency);

    public Money Abs() => new(Math.Abs(Amount), Currency);

    public int CompareTo(Money? other)
    {
        if (other is null) return 1;
        EnsureSameCurrency(other);
        return Amount.CompareTo(other.Amount);
    }

    public static Money operator +(Money left, Money right) => left.Add(right);

    public static Money operator -(Money left, Money right) => left.Subtract(right);

    public static bool operator >(Money left, Money right) => left.CompareTo(right) > 0;

    public static bool operator <(Money left, Money right) => left.CompareTo(right) < 0;

    public static bool operator >=(Money left, Money right) => left.CompareTo(right) >= 0;

    public static bool operator <=(Money left, Money right) => left.CompareTo(right) <= 0;

    private void EnsureSameCurrency(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Farkli para birimleri islenemez: {Currency} ile {other.Currency}. FX cevrimi v1 kapsam disi.");
    }

    private static string Normalize(string currency)
    {
        if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3)
            throw new ArgumentException("Para birimi 3 harfli ISO-4217 kodu olmalidir.", nameof(currency));
        return currency.ToUpperInvariant();
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Amount;
        yield return Currency;
    }

    public override string ToString() => $"{Amount.ToString("N2", CultureInfo.InvariantCulture)} {Currency}";
}

namespace BankOps.Shared.Kernel.Abstractions;

/// <summary>
/// Faiz tahakkuku ve gun sonu islemleri tarihe bagli oldugu icin zaman enjekte edilir;
/// testlerde <c>FixedClock</c> ile is gunu ileri sarilabilir.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }

    /// <summary>Operasyonel is gunu (gun sonu batch'i bu tarihi kapatir).</summary>
    DateOnly BusinessDate { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public DateOnly BusinessDate => DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);
}

public sealed class FixedClock(DateTimeOffset fixedUtcNow) : IClock
{
    public DateTimeOffset UtcNow { get; private set; } = fixedUtcNow;

    public DateOnly BusinessDate => DateOnly.FromDateTime(UtcNow.UtcDateTime);

    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}

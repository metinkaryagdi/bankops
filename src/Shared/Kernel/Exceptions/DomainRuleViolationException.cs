using BankOps.Shared.Kernel.Results;

namespace BankOps.Shared.Kernel.Exceptions;

/// <summary>
/// Aggregate invariant'i ihlal edildiginde firlatilir. Bu bir "beklenen is hatasi" degil,
/// KODUN HATASI demektir — beklenen is hatalari <see cref="Result"/> ile donulur.
/// Ornek: cift tarafli kayit dengesizligi.
/// </summary>
public sealed class DomainRuleViolationException(string code, string message)
    : Exception($"[{code}] {message}")
{
    public string Code { get; } = code;

    public Error ToError() => Error.Rule(Code, Message);
}

public static class DomainGuard
{
    public static void Against(bool condition, string code, string message)
    {
        if (condition) throw new DomainRuleViolationException(code, message);
    }

    public static T NotNull<T>(T? value, string code, string message) where T : class =>
        value ?? throw new DomainRuleViolationException(code, message);
}

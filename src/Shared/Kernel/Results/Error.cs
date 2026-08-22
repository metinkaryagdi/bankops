namespace BankOps.Shared.Kernel.Results;

public enum ErrorType
{
    None = 0,
    Validation = 1,
    NotFound = 2,
    Conflict = 3,
    Forbidden = 4,
    BusinessRule = 5,
    Unexpected = 6,

    /// <summary>
    /// Istek hizi sinirlandi (429). Bugun yalnizca rate limiter uretiyor — ama tip burada
    /// cunku hata sozlesmesi TEK yerden okunur: <c>errorType</c> alanini altyapinin
    /// enum disi bir metinle doldurmasi, sozlesmeyi iki parcaya bolerdi.
    /// </summary>
    TooManyRequests = 7
}

/// <summary>
/// Exception yerine akis kontrolu icin kullanilan hata tasiyicisi.
/// Kod (<c>ledger.insufficient_funds</c>) API ve frontend tarafinda stabil sozlesmedir.
/// </summary>
public sealed record Error(string Code, string Message, ErrorType Type = ErrorType.BusinessRule)
{
    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.None);

    public static Error Validation(string code, string message) => new(code, message, ErrorType.Validation);

    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);

    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);

    public static Error Forbidden(string code, string message) => new(code, message, ErrorType.Forbidden);

    public static Error Rule(string code, string message) => new(code, message, ErrorType.BusinessRule);

    public static Error TooManyRequests(string code, string message) => new(code, message, ErrorType.TooManyRequests);

    public static Error Unexpected(string code, string message) => new(code, message, ErrorType.Unexpected);

    public override string ToString() => $"[{Code}] {Message}";
}

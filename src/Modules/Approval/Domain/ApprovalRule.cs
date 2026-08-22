using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Approval.Domain;

/// <summary>
/// Konfigure edilebilir onay esigi. Kural KODA GOMULU DEGILDIR: veritabaninda durur,
/// Admin ekranindan degistirilebilir. Ornek: "Ledger.HighValueTransfer >= 50.000 TL ise
/// BranchManager onayi gerekir".
/// </summary>
public sealed class ApprovalRule : AggregateRoot<Guid>
{
    private ApprovalRule() { }

    private ApprovalRule(
        Guid id,
        string code,
        string requestType,
        decimal minAmount,
        string currency,
        string requiredRole,
        int priority,
        string description) : base(id)
    {
        Code = code;
        RequestType = requestType;
        MinAmount = minAmount;
        Currency = currency;
        RequiredRole = requiredRole;
        Priority = priority;
        Description = description;
        IsActive = true;
    }

    public string Code { get; private set; } = null!;

    public string RequestType { get; private set; } = null!;

    /// <summary>Bu tutar ve UZERI icin onay gerekir. 0 ise tip her zaman onaya duser.</summary>
    public decimal MinAmount { get; private set; }

    public string Currency { get; private set; } = Money.DefaultCurrency;

    public string RequiredRole { get; private set; } = null!;

    /// <summary>Birden fazla kural eslesirse buyuk oncelikli olan kazanir.</summary>
    public int Priority { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public bool IsActive { get; private set; }

    public static Result<ApprovalRule> Create(
        string code,
        string requestType,
        decimal minAmount,
        string currency,
        string requiredRole,
        int priority,
        string description)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Result.Failure<ApprovalRule>(Error.Validation("approval.rule.invalid_code", "Kural kodu zorunludur."));

        if (minAmount < 0m)
            return Result.Failure<ApprovalRule>(Error.Validation("approval.rule.negative_threshold", "Esik negatif olamaz."));

        if (!BankOpsRoles.IsAssignable(requiredRole))
            return Result.Failure<ApprovalRule>(Error.Validation("approval.rule.invalid_role", $"'{requiredRole}' gecerli bir rol degil."));

        return Result.Success(new ApprovalRule(
            Guid.NewGuid(), code.Trim(), requestType, minAmount, currency.ToUpperInvariant(),
            requiredRole, priority, description));
    }

    public static ApprovalRule Seed(
        Guid id, string code, string requestType, decimal minAmount, string currency,
        string requiredRole, int priority, string description) =>
        new(id, code, requestType, minAmount, currency, requiredRole, priority, description);

    public Result Update(decimal minAmount, string requiredRole, int priority, string description, bool isActive)
    {
        if (minAmount < 0m)
            return Result.Failure(Error.Validation("approval.rule.negative_threshold", "Esik negatif olamaz."));

        if (!BankOpsRoles.IsAssignable(requiredRole))
            return Result.Failure(Error.Validation("approval.rule.invalid_role", $"'{requiredRole}' gecerli bir rol degil."));

        MinAmount = minAmount;
        RequiredRole = requiredRole;
        Priority = priority;
        Description = description;
        IsActive = isActive;
        return Result.Success();
    }

    /// <summary>Tutarsiz para birimi ya da esik altindaki tutar bu kurali tetiklemez.</summary>
    public bool Matches(string requestType, decimal? amount, string currency)
    {
        if (!IsActive) return false;
        if (!string.Equals(RequestType, requestType, StringComparison.Ordinal)) return false;
        if (!string.Equals(Currency, currency, StringComparison.OrdinalIgnoreCase)) return false;

        // Tutar tasimayan talepler (ornegin hesap kapatma) yalnizca esigi 0 olan kurallara duser.
        if (amount is null) return MinAmount == 0m;

        return amount.Value >= MinAmount;
    }
}

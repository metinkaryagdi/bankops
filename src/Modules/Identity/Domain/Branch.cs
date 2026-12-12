using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Identity.Domain;

public sealed class Branch : AggregateRoot<Guid>
{
    private Branch() { }

    private Branch(Guid id, string code, string name, string city, DateTimeOffset createdAtUtc) : base(id)
    {
        Code = code;
        Name = name;
        City = city;
        IsActive = true;
        CreatedAtUtc = createdAtUtc;
    }

    public string Code { get; private set; } = null!;

    public string Name { get; private set; } = null!;

    public string City { get; private set; } = null!;

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public static Result<Branch> Create(string code, string name, string city, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length is < 3 or > 10)
            return Result.Failure<Branch>(Error.Validation("identity.branch.invalid_code", "Şube kodu 3-10 karakter olmalıdır."));

        if (string.IsNullOrWhiteSpace(name))
            return Result.Failure<Branch>(Error.Validation("identity.branch.invalid_name", "Şube adı zorunludur."));

        return Result.Success(new Branch(Guid.NewGuid(), code.Trim().ToUpperInvariant(), name.Trim(), city.Trim(), nowUtc));
    }

    /// <summary>Seed/migration senaryolarinda deterministik kimlik gerektigi icin ayri fabrika.</summary>
    public static Branch Seed(Guid id, string code, string name, string city, DateTimeOffset nowUtc) =>
        new(id, code, name, city, nowUtc);

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;
}

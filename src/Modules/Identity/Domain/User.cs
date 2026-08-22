using BankOps.Modules.Identity.Domain.Events;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Identity.Domain;

public sealed class User : AggregateRoot<Guid>
{
    public const int MaxFailedLoginAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private User() { }

    private User(
        Guid id,
        string userName,
        string email,
        string fullName,
        string passwordHash,
        string role,
        Guid? branchId,
        DateTimeOffset createdAtUtc) : base(id)
    {
        UserName = userName;
        Email = email;
        FullName = fullName;
        PasswordHash = passwordHash;
        Role = role;
        BranchId = branchId;
        IsActive = true;
        CreatedAtUtc = createdAtUtc;
    }

    public string UserName { get; private set; } = null!;

    public string Email { get; private set; } = null!;

    public string FullName { get; private set; } = null!;

    public string PasswordHash { get; private set; } = null!;

    public string Role { get; private set; } = null!;

    /// <summary>Admin gibi merkezi roller sube bagimsiz olabilir.</summary>
    public Guid? BranchId { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? LastLoginAtUtc { get; private set; }

    public int FailedLoginCount { get; private set; }

    public DateTimeOffset? LockedUntilUtc { get; private set; }

    /// <summary>
    /// Admin tarafindan sifresi sifirlanmis bir kullanicinin, gecici sifreyle giris yaptiktan
    /// sonra KENDI secimiyle yeni bir sifre koymasi zorunludur. Bu bayrak dusene kadar
    /// frontend kullaniciyi baska hicbir ekrana birakmaz.
    /// </summary>
    public bool MustChangePassword { get; private set; }

    public bool IsLockedOut(DateTimeOffset nowUtc) => LockedUntilUtc is not null && LockedUntilUtc > nowUtc;

    public static Result<User> Create(
        string userName,
        string email,
        string fullName,
        string passwordHash,
        string role,
        Guid? branchId,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(userName) || userName.Trim().Length < 3)
            return Result.Failure<User>(Error.Validation("identity.user.invalid_username", "Kullanici adi en az 3 karakter olmalidir."));

        if (!BankOpsRoles.IsAssignable(role))
            return Result.Failure<User>(Error.Validation("identity.user.invalid_role", $"'{role}' atanabilir bir rol degil."));

        // KURAL: Admin disindaki tum roller bir subeye bagli olmak zorundadir.
        // Sube bazli yetkilendirme ve maker-checker rotasyonu buna dayanir.
        if (role != BankOpsRoles.Admin && branchId is null)
            return Result.Failure<User>(Error.Validation("identity.user.branch_required", $"'{role}' rolu icin sube zorunludur."));

        var user = new User(
            Guid.NewGuid(),
            userName.Trim().ToLowerInvariant(),
            email.Trim().ToLowerInvariant(),
            fullName.Trim(),
            passwordHash,
            role,
            branchId,
            nowUtc);

        user.Raise(new UserCreatedDomainEvent(user.Id, user.UserName, user.Role, user.BranchId));
        return Result.Success(user);
    }

    public static User Seed(
        Guid id,
        string userName,
        string email,
        string fullName,
        string passwordHash,
        string role,
        Guid? branchId,
        DateTimeOffset nowUtc) =>
        new(id, userName, email, fullName, passwordHash, role, branchId, nowUtc);

    public Result RecordSuccessfulLogin(DateTimeOffset nowUtc)
    {
        if (!IsActive)
            return Result.Failure(Error.Forbidden("identity.user.inactive", "Kullanici pasif durumda."));

        if (IsLockedOut(nowUtc))
            return Result.Failure(Error.Forbidden(
                "identity.user.locked_out",
                $"Hesap {LockedUntilUtc:HH:mm} (UTC) saatine kadar kilitli."));

        FailedLoginCount = 0;
        LockedUntilUtc = null;
        LastLoginAtUtc = nowUtc;
        Raise(new UserLoggedInDomainEvent(Id, UserName, Role, BranchId));
        return Result.Success();
    }

    public void RecordFailedLogin(DateTimeOffset nowUtc)
    {
        FailedLoginCount++;
        if (FailedLoginCount >= MaxFailedLoginAttempts)
        {
            LockedUntilUtc = nowUtc.Add(LockoutDuration);
            FailedLoginCount = 0;
            Raise(new UserLockedOutDomainEvent(Id, UserName, LockedUntilUtc.Value));
        }
    }

    public Result ChangeRole(string newRole, Guid? newBranchId)
    {
        if (!BankOpsRoles.IsAssignable(newRole))
            return Result.Failure(Error.Validation("identity.user.invalid_role", $"'{newRole}' atanabilir bir rol degil."));

        if (newRole != BankOpsRoles.Admin && newBranchId is null)
            return Result.Failure(Error.Validation("identity.user.branch_required", $"'{newRole}' rolu icin sube zorunludur."));

        var previousRole = Role;
        Role = newRole;
        BranchId = newBranchId;
        Raise(new UserRoleChangedDomainEvent(Id, UserName, previousRole, newRole, newBranchId));
        return Result.Success();
    }

    public void Deactivate()
    {
        if (!IsActive) return;
        IsActive = false;
        Raise(new UserDeactivatedDomainEvent(Id, UserName));
    }

    public void Activate() => IsActive = true;

    /// <summary>
    /// Kullanicinin KENDI iradesiyle sifresini koymasi (ilk giriste zorunlu degisim dahil).
    /// <see cref="MustChangePassword"/> burada dusurulur: gecici sifreyi kendi secimiyle
    /// degistiren kullanici artik zorunlu degisim akisinda degildir.
    /// </summary>
    public void SetPasswordHash(string passwordHash)
    {
        PasswordHash = passwordHash;
        MustChangePassword = false;
    }

    /// <summary>
    /// Admin tarafindan sifre sifirlama: geçici bir sifre atanir ve ilk girişte zorunlu
    /// degisim isaretlenir.
    /// <para>
    /// KARAR NOTU — neden ayri bir metot, <see cref="SetPasswordHash"/> degil? Ikisi farkli
    /// olgulardir: biri kullanicinin kendi eylemi, digeri BASKA BIRININ (admin) hesap uzerinde
    /// aldigi bir karar. Ayri domain event'ler (dolayisiyla ayri audit satirlari) uretmeleri
    /// gerekir — <c>Identity.PasswordReset</c> gorevler ayriligi acisindan kendi basina
    /// izlenebilir olmalidir.
    /// </para>
    /// </summary>
    public void ResetPasswordByAdmin(string temporaryPasswordHash)
    {
        PasswordHash = temporaryPasswordHash;
        MustChangePassword = true;
        Raise(new PasswordResetDomainEvent(Id, UserName));
    }
}

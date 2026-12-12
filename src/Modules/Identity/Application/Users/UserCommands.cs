using BankOps.Modules.Identity.Application.Abstractions;
using BankOps.Modules.Identity.Domain;
using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Identity.Application.Users;

public sealed record CreateUserCommand(
    string UserName,
    string Email,
    string FullName,
    string Password,
    string Role,
    Guid? BranchId) : IRequest<Result<Guid>>;

public sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        RuleFor(x => x.UserName).NotEmpty().MinimumLength(3).MaximumLength(64);
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
        RuleFor(x => x.Role).NotEmpty().Must(BankOpsRoles.IsAssignable)
            .WithMessage("Geçersiz rol. Atanabilir roller: " + string.Join(", ", BankOpsRoles.All));
    }
}

internal sealed class CreateUserCommandHandler(
    IdentityDbContext dbContext,
    IPasswordHasher passwordHasher,
    IClock clock)
    : IRequestHandler<CreateUserCommand, Result<Guid>>
{
    public async Task<Result<Guid>> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        var userName = request.UserName.Trim().ToLowerInvariant();

        if (await dbContext.Users.AnyAsync(u => u.UserName == userName, cancellationToken))
            return Result.Failure<Guid>(Error.Conflict("identity.user.duplicate", "Bu kullanıcı adı zaten kayıtlı."));

        if (request.BranchId is not null &&
            !await dbContext.Branches.AnyAsync(b => b.Id == request.BranchId && b.IsActive, cancellationToken))
        {
            return Result.Failure<Guid>(Error.NotFound("identity.branch.not_found", "Şube bulunamadı veya pasif."));
        }

        var createResult = User.Create(
            userName,
            request.Email,
            request.FullName,
            passwordHasher.Hash(request.Password),
            request.Role,
            request.BranchId,
            clock.UtcNow);

        if (createResult.IsFailure) return Result.Failure<Guid>(createResult.Error);

        dbContext.Users.Add(createResult.Value);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(createResult.Value.Id);
    }
}

public sealed record ChangeUserRoleCommand(Guid UserId, string NewRole, Guid? NewBranchId) : IRequest<Result>;

internal sealed class ChangeUserRoleCommandHandler(IdentityDbContext dbContext)
    : IRequestHandler<ChangeUserRoleCommand, Result>
{
    public async Task<Result> Handle(ChangeUserRoleCommand request, CancellationToken cancellationToken)
    {
        var user = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);
        if (user is null)
            return Result.Failure(Error.NotFound("identity.user.not_found", "Kullanıcı bulunamadı."));

        var result = user.ChangeRole(request.NewRole, request.NewBranchId);
        if (result.IsFailure) return result;

        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

public sealed record DeactivateUserCommand(Guid UserId) : IRequest<Result>;

internal sealed class DeactivateUserCommandHandler(IdentityDbContext dbContext, ICurrentUser currentUser)
    : IRequestHandler<DeactivateUserCommand, Result>
{
    public async Task<Result> Handle(DeactivateUserCommand request, CancellationToken cancellationToken)
    {
        if (request.UserId == currentUser.UserId)
            return Result.Failure(Error.Rule("identity.user.self_deactivate", "Kullanıcı kendi hesabını pasifleştiremez."));

        var user = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);
        if (user is null)
            return Result.Failure(Error.NotFound("identity.user.not_found", "Kullanıcı bulunamadı."));

        user.Deactivate();
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <summary>Yanit sifreyi DUZ METIN olarak tasir — YALNIZCA bu yanitta, bir kez.</summary>
public sealed record ResetUserPasswordResult(string TemporaryPassword, int RevokedSessionCount);

public sealed record ResetUserPasswordCommand(Guid UserId) : IRequest<Result<ResetUserPasswordResult>>;

/// <summary>
/// Admin baskasinin sifresini sifirlar: geçici bir sifre uretilir, kullanici ilk giriste
/// zorunlu degisime dusurulur (<see cref="User.MustChangePassword"/>) ve TUM aktif oturum
/// biletleri dusurulur.
/// <para>
/// KARAR NOTU — neden tum biletler dusurulur? Ayni gerekce <c>ChangePasswordCommand</c> ile
/// paylasilir ve burada DAHA GUCLUDUR: sifreyi degistiren kisi hesap sahibinin KENDISI degil.
/// Acik birakilmis bir oturum, sifirlanan yeni sifreyle birlikte hesaba iki ayri erisim yolu
/// birakirdi.
/// </para>
/// </summary>
internal sealed class ResetUserPasswordCommandHandler(
    IdentityDbContext dbContext,
    IPasswordHasher passwordHasher,
    ITemporaryPasswordGenerator temporaryPasswordGenerator,
    IClock clock)
    : IRequestHandler<ResetUserPasswordCommand, Result<ResetUserPasswordResult>>
{
    public async Task<Result<ResetUserPasswordResult>> Handle(
        ResetUserPasswordCommand request,
        CancellationToken cancellationToken)
    {
        var user = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);
        if (user is null)
            return Result.Failure<ResetUserPasswordResult>(
                Error.NotFound("identity.user.not_found", "Kullanıcı bulunamadı."));

        if (!user.IsActive)
            return Result.Failure<ResetUserPasswordResult>(Error.Rule(
                "identity.user.inactive", "Pasif kullanıcının şifresi sıfırlanamaz."));

        var now = clock.UtcNow;
        var temporaryPassword = temporaryPasswordGenerator.Generate();

        user.ResetPasswordByAdmin(passwordHasher.Hash(temporaryPassword));

        var activeSessions = await dbContext.RefreshTokens
            .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);

        foreach (var token in activeSessions)
        {
            token.Revoke(now, RefreshTokenRevocationReasons.AdminPasswordReset);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new ResetUserPasswordResult(temporaryPassword, activeSessions.Count));
    }
}

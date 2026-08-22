using BankOps.Modules.Identity.Application.Abstractions;
using BankOps.Modules.Identity.Domain;
using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Identity.Application.Authentication;

public sealed record ChangePasswordResponse(int RevokedSessionCount);

/// <summary>
/// Kullanicinin KENDI sifresini degistirmesi.
/// <para>
/// Admin'in baskasinin sifresini sifirlamasi AYRI bir uctur
/// (<c>POST /identity/users/{id}/reset-password</c>, bkz. <c>ResetUserPasswordCommand</c>):
/// gecici sifre uretir, <c>User.MustChangePassword</c> isaretler ve gorevler ayriligi
/// acisindan kendi denetim izini (<c>Identity.PasswordReset</c>) uretir. Buradaki uc
/// yalnizca oturum sahibine dokunur; kullanici gecici sifreyi de BU ucla degistirir —
/// <see cref="User.SetPasswordHash"/> zorunlu degisim isaretini kendiliginden dusurur.
/// </para>
/// </summary>
public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword)
    : IRequest<Result<ChangePasswordResponse>>;

public sealed class ChangePasswordCommandValidator : AbstractValidator<ChangePasswordCommand>
{
    public const int MinimumLength = 10;

    public ChangePasswordCommandValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(256);

        RuleFor(x => x.NewPassword)
            .NotEmpty()
            .MinimumLength(MinimumLength)
            .WithMessage($"Yeni sifre en az {MinimumLength} karakter olmalidir.")
            .MaximumLength(256);

        RuleFor(x => x.NewPassword)
            .NotEqual(x => x.CurrentPassword)
            .WithMessage("Yeni sifre mevcut sifreyle ayni olamaz.");
    }
}

internal sealed class ChangePasswordCommandHandler(
    IdentityDbContext dbContext,
    IPasswordHasher passwordHasher,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<ChangePasswordCommand, Result<ChangePasswordResponse>>
{
    public async Task<Result<ChangePasswordResponse>> Handle(
        ChangePasswordCommand request,
        CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;

        var user = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user is null)
            return Result.Failure<ChangePasswordResponse>(
                Error.NotFound("identity.user.not_found", "Kullanici bulunamadi."));

        // Mevcut sifre SORULUR: acik birakilmis bir oturumu ele geciren birinin
        // hesabi kalicilastirmasini engelleyen tek kontrol budur.
        if (!passwordHasher.Verify(request.CurrentPassword, user.PasswordHash))
        {
            return Result.Failure<ChangePasswordResponse>(Error.Forbidden(
                "identity.password.current_mismatch", "Mevcut sifre hatali."));
        }

        var now = clock.UtcNow;
        user.SetPasswordHash(passwordHasher.Hash(request.NewPassword));

        // KRITIK: sifre degisimi DIGER oturumlari da dusurur. Sifre degistirmenin en yaygin
        // sebebi "birisi erisiyor olabilir" endisesidir; acik biletleri birakmak bu islemi
        // anlamsiz kilardi. Istemcinin kendi bileti de dusurulur, cunku hangi biletin
        // cagirana ait oldugunu bilmek icin bileti govdede istemek gerekirdi — sifre
        // degistiren kullanicinin yeniden giris yapmasi kabul edilebilir bir bedeldir.
        var activeSessions = await dbContext.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null && t.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);

        foreach (var token in activeSessions)
        {
            token.Revoke(now, RefreshTokenRevocationReasons.PasswordChanged);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new ChangePasswordResponse(activeSessions.Count));
    }
}

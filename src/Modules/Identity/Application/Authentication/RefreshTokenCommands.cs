using BankOps.Modules.Identity.Application.Abstractions;
using BankOps.Modules.Identity.Domain;
using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Identity.Application.Authentication;

/// <summary>
/// Oturumu uzatir: gecerli bir refresh token karsiliginda YENI bir access token ve
/// YENI bir refresh token doner (rotasyon).
/// </summary>
public sealed record RefreshSessionCommand(string RefreshToken) : IRequest<Result<LoginResponse>>;

public sealed class RefreshSessionCommandValidator : AbstractValidator<RefreshSessionCommand>
{
    public RefreshSessionCommandValidator() =>
        RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(256);
}

internal sealed class RefreshSessionCommandHandler(
    IdentityDbContext dbContext,
    IJwtTokenGenerator tokenGenerator,
    IRefreshTokenService refreshTokens,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<RefreshSessionCommandHandler> logger)
    : IRequestHandler<RefreshSessionCommand, Result<LoginResponse>>
{
    /// <summary>
    /// Gecersiz / suresi dolmus / iptal edilmis biletlerin HEPSI ayni hatayi doner:
    /// hangisi oldugunu soylemek saldirgana bilgi verirdi.
    /// </summary>
    private static readonly Error InvalidToken = Error.Forbidden(
        "identity.refresh_token.invalid",
        "Oturum bileti gecersiz ya da suresi dolmus. Yeniden giris yapin.");

    public async Task<Result<LoginResponse>> Handle(
        RefreshSessionCommand request,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var hash = refreshTokens.Hash(request.RefreshToken);

        var token = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);

        if (token is null) return Result.Failure<LoginResponse>(InvalidToken);

        // YENIDEN KULLANIM TESPITI: iptal edilmis bir bilet yeniden sunuldu.
        // Hangi tarafin saldirgan oldugu bilinemez, bu yuzden ikisi de dusurulur.
        if (token.IsRevoked)
        {
            var revoked = await RevokeAllActiveAsync(
                token.UserId, now, RefreshTokenRevocationReasons.ReuseDetected, cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogWarning(
                "Iptal edilmis refresh token yeniden sunuldu. Kullanici={UserId}, dusurulen aktif bilet={Count}",
                token.UserId, revoked);

            return Result.Failure<LoginResponse>(InvalidToken);
        }

        if (token.IsExpired(now)) return Result.Failure<LoginResponse>(InvalidToken);

        var user = await dbContext.Users.FirstOrDefaultAsync(u => u.Id == token.UserId, cancellationToken);

        // Hesap pasife alinmissa oturum uzatilmaz: access token'in kisa olmasinin
        // butun amaci bu kararin en gec 15 dakika icinde etkili olmasidir.
        if (user is null || !user.IsActive)
        {
            token.Revoke(now, RefreshTokenRevocationReasons.ReuseDetected);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Result.Failure<LoginResponse>(InvalidToken);
        }

        var branch = user.BranchId is null
            ? null
            : await dbContext.Branches.FirstOrDefaultAsync(b => b.Id == user.BranchId, cancellationToken);

        var (accessToken, expiresAt) = tokenGenerator.Generate(user, branch);

        // ROTASYON: yeni bilet uretilir, eskisi ona baglanarak iptal edilir.
        var rawRefreshToken = refreshTokens.GenerateToken();

        var issued = RefreshToken.Issue(
            user.Id, refreshTokens.Hash(rawRefreshToken), now, refreshTokens.Lifetime, currentUser.IpAddress);

        dbContext.RefreshTokens.Add(issued);
        token.Revoke(now, RefreshTokenRevocationReasons.Rotated, issued.Id);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new LoginResponse(
            accessToken,
            expiresAt,
            rawRefreshToken,
            issued.ExpiresAtUtc,
            user.Id,
            user.UserName,
            user.FullName,
            user.Role,
            user.BranchId,
            branch?.Code,
            branch?.Name,
            user.MustChangePassword));
    }

    private async Task<int> RevokeAllActiveAsync(
        Guid userId,
        DateTimeOffset nowUtc,
        string reason,
        CancellationToken cancellationToken)
    {
        var active = await dbContext.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null && t.ExpiresAtUtc > nowUtc)
            .ToListAsync(cancellationToken);

        foreach (var token in active) token.Revoke(nowUtc, reason);

        return active.Count;
    }
}

/// <summary>
/// Cikis: sunulan bilet iptal edilir.
/// <para>
/// KARAR NOTU: Access token iptal EDILEMEZ — cikis yapmak onu gecersiz kilmaz, yalnizca
/// suresi dolunca (en fazla 15 dk) yenilenemez. Gercek anlamda "aninda cikis" istemek,
/// her istekte veritabanina bakan bir kara liste demektir; JWT'nin butun kazancini
/// (durumsuz dogrulama) geri verirdi. 15 dakikalik pencere bilincli takastir.
/// </para>
/// </summary>
public sealed record SignOutCommand(string? RefreshToken) : IRequest<Result>;

internal sealed class SignOutCommandHandler(
    IdentityDbContext dbContext,
    IRefreshTokenService refreshTokens,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<SignOutCommand, Result>
{
    public async Task<Result> Handle(SignOutCommand request, CancellationToken cancellationToken)
    {
        // Bilet verilmediyse yapacak bir sey yok: cikis her kosulda BASARILI doner,
        // aksi halde istemci "cikamadim" diye ekranda kalirdi.
        if (string.IsNullOrWhiteSpace(request.RefreshToken)) return Result.Success();

        var hash = refreshTokens.Hash(request.RefreshToken);
        var userId = currentUser.UserId;

        // Kapsam oturum sahibiyle SINIRLI: baskasinin biletini dusurmek bir cikis degil,
        // hizmet engelleme olurdu.
        var token = await dbContext.RefreshTokens
            .FirstOrDefaultAsync(t => t.TokenHash == hash && t.UserId == userId, cancellationToken);

        if (token is null) return Result.Success();

        token.Revoke(clock.UtcNow, RefreshTokenRevocationReasons.SignedOut);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}

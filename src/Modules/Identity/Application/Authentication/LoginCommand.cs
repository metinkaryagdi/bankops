using BankOps.Modules.Identity.Application.Abstractions;
using BankOps.Modules.Identity.Domain;
using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Identity.Application.Authentication;

public sealed record LoginCommand(string UserName, string Password) : IRequest<Result<LoginResponse>>;

public sealed record LoginResponse(
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    /// <summary>Uzun omurlu oturum bileti. YALNIZCA burada gorunur; sunucu ozetini saklar.</summary>
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAtUtc,
    Guid UserId,
    string UserName,
    string FullName,
    string Role,
    Guid? BranchId,
    string? BranchCode,
    string? BranchName,
    /// <summary>Admin sifreyi sifirladiysa true — istemci baska hicbir ekrana birakmamalidir.</summary>
    bool MustChangePassword);

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.UserName).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(256);
    }
}

internal sealed class LoginCommandHandler(
    IdentityDbContext dbContext,
    IPasswordHasher passwordHasher,
    IJwtTokenGenerator tokenGenerator,
    IRefreshTokenService refreshTokens,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<LoginCommand, Result<LoginResponse>>
{
    // Kullanici adinin var olup olmadigini sizdirmamak icin tum basarisiz yollar ayni hatayi doner.
    private static readonly Error InvalidCredentials =
        Error.Forbidden("identity.invalid_credentials", "Kullanici adi veya sifre hatali.");

    public async Task<Result<LoginResponse>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var userName = request.UserName.Trim().ToLowerInvariant();

        var user = await dbContext.Users.FirstOrDefaultAsync(u => u.UserName == userName, cancellationToken);
        if (user is null) return Result.Failure<LoginResponse>(InvalidCredentials);

        var now = clock.UtcNow;

        if (user.IsLockedOut(now))
        {
            return Result.Failure<LoginResponse>(Error.Forbidden(
                "identity.user.locked_out",
                "Cok fazla basarisiz deneme nedeniyle hesap gecici olarak kilitlendi."));
        }

        if (!passwordHasher.Verify(request.Password, user.PasswordHash))
        {
            user.RecordFailedLogin(now);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Result.Failure<LoginResponse>(InvalidCredentials);
        }

        var loginResult = user.RecordSuccessfulLogin(now);
        if (loginResult.IsFailure) return Result.Failure<LoginResponse>(loginResult.Error);

        var branch = user.BranchId is null
            ? null
            : await dbContext.Branches.FirstOrDefaultAsync(b => b.Id == user.BranchId, cancellationToken);

        var (token, expiresAt) = tokenGenerator.Generate(user, branch);

        // Her giris YENI bir bilet uretir; onceki cihazlarin oturumu dusurulmez —
        // bir kullanicinin gise makinesi ve dizustunden ayni anda calismasi normaldir.
        var rawRefreshToken = refreshTokens.GenerateToken();

        var refreshToken = RefreshToken.Issue(
            user.Id, refreshTokens.Hash(rawRefreshToken), now, refreshTokens.Lifetime, currentUser.IpAddress);

        dbContext.RefreshTokens.Add(refreshToken);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new LoginResponse(
            token,
            expiresAt,
            rawRefreshToken,
            refreshToken.ExpiresAtUtc,
            user.Id,
            user.UserName,
            user.FullName,
            user.Role,
            user.BranchId,
            branch?.Code,
            branch?.Name,
            user.MustChangePassword));
    }
}

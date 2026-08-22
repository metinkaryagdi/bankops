using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using BankOps.Modules.Identity.Application.Abstractions;
using BankOps.Modules.Identity.Domain;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace BankOps.Modules.Identity.Infrastructure.Security;

internal sealed class JwtTokenGenerator(IOptions<JwtOptions> options, IClock clock) : IJwtTokenGenerator
{
    private readonly JwtOptions _options = options.Value;

    public (string AccessToken, DateTimeOffset ExpiresAtUtc) Generate(User user, Branch? branch)
    {
        var now = clock.UtcNow;
        var expiresAt = now.AddMinutes(_options.AccessTokenLifetimeMinutes);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(BankOpsClaims.UserName, user.UserName),
            new(BankOpsClaims.FullName, user.FullName),
            new(ClaimTypes.Role, user.Role),
            new(BankOpsClaims.Role, user.Role)
        };

        if (user.BranchId is not null)
            claims.Add(new Claim(BankOpsClaims.BranchId, user.BranchId.Value.ToString()));

        if (branch is not null)
            claims.Add(new Claim(BankOpsClaims.BranchCode, branch.Code));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_options.SigningKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expiresAt.UtcDateTime,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}

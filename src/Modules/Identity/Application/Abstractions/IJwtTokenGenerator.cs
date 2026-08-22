using BankOps.Modules.Identity.Domain;

namespace BankOps.Modules.Identity.Application.Abstractions;

public interface IJwtTokenGenerator
{
    (string AccessToken, DateTimeOffset ExpiresAtUtc) Generate(User user, Branch? branch);
}

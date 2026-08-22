using System.Text;
using BankOps.Modules.Identity.Application.Abstractions;
using BankOps.Modules.Identity.Infrastructure;
using BankOps.Modules.Identity.Infrastructure.Directory;
using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Modules.Identity.Infrastructure.Security;
using BankOps.Shared.Contracts.Identity;
using BankOps.Shared.Contracts.Retention;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace BankOps.Modules.Identity;

/// <summary>
/// Kimlik dogrulama ve RBAC. Auth semasini ve yetki policy'lerini BU MODUL kaydeder —
/// host sadece <c>UseAuthentication/UseAuthorization</c> cagirir.
/// </summary>
public sealed class IdentityModule : IModule
{
    public string Name => BankOpsModules.Identity;

    public string Schema => BankOpsSchemas.Identity;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<IdentityDbContext>(configuration, Schema);

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddSingleton<IRefreshTokenService, RefreshTokenService>();
        services.AddSingleton<ITemporaryPasswordGenerator, TemporaryPasswordGenerator>();
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IdentitySeeder>();

        // Modul KENDI verisinin omrunu kendisi soyler; orkestratör hangi tablo oldugunu bilmez.
        services.AddScoped<IRetentionPolicy, RefreshTokenRetentionPolicy>();

        RegisterAuthentication(services, configuration);
        RegisterAuthorization(services);
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true))
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        if (configuration.GetValue("BankOps:SeedDemoData", true))
        {
            var seeder = scope.ServiceProvider.GetRequiredService<IdentitySeeder>();
            await seeder.SeedAsync(cancellationToken);
        }
    }

    private static void RegisterAuthentication(IServiceCollection services, IConfiguration configuration)
    {
        var jwt = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
                  ?? throw new InvalidOperationException("Jwt bolumu appsettings icinde tanimli degil.");

        if (string.IsNullOrWhiteSpace(jwt.SigningKey) || jwt.SigningKey.Length < 32)
            throw new InvalidOperationException("Jwt:SigningKey en az 32 karakter olmalidir.");

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                    ClockSkew = TimeSpan.FromSeconds(30)
                };

                // SignalR WebSocket el sikismasinda Authorization header tasinamaz;
                // token query string'den okunur (sadece /hubs altinda).
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        var path = context.HttpContext.Request.Path;

                        if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                            context.Token = accessToken;

                        return Task.CompletedTask;
                    }
                };
            });
    }

    private static void RegisterAuthorization(IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .AddPolicy(BankOpsPolicies.TellerOperations, policy =>
                policy.RequireRole(BankOpsRoles.Teller, BankOpsRoles.BranchManager, BankOpsRoles.Admin))
            .AddPolicy(BankOpsPolicies.LoanOperations, policy =>
                policy.RequireRole(BankOpsRoles.LoanOfficer, BankOpsRoles.BranchManager, BankOpsRoles.Admin))
            .AddPolicy(BankOpsPolicies.ApprovalDecision, policy =>
                policy.RequireRole(BankOpsRoles.BranchManager, BankOpsRoles.ComplianceOfficer, BankOpsRoles.Admin))
            .AddPolicy(BankOpsPolicies.ComplianceReview, policy =>
                policy.RequireRole(BankOpsRoles.ComplianceOfficer, BankOpsRoles.Admin))
            .AddPolicy(BankOpsPolicies.BackOfficeOperations, policy =>
                policy.RequireRole(BankOpsRoles.BackOffice, BankOpsRoles.Admin))
            .AddPolicy(BankOpsPolicies.AuditRead, policy =>
                policy.RequireRole(
                    BankOpsRoles.BranchManager, BankOpsRoles.ComplianceOfficer,
                    BankOpsRoles.BackOffice, BankOpsRoles.Admin))
            .AddPolicy(BankOpsPolicies.AdminOnly, policy =>
                policy.RequireRole(BankOpsRoles.Admin));
    }
}

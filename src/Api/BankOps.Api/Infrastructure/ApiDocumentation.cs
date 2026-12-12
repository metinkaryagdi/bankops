using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace BankOps.Api.Infrastructure;

internal static class ApiDocumentation
{
    public const string DocumentName = "v1";

    public static IServiceCollection AddBankOpsSwagger(this IServiceCollection services) =>
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc(DocumentName, new OpenApiInfo
            {
                Title = "BankOps — Banka Operasyon Simülasyon Platformu",
                Version = "v1",
                Description =
                    "Modular monolith, DDD tabanlı iç operasyon sistemi.\n\n" +
                    "**Roller:** Teller, LoanOfficer, BranchManager, ComplianceOfficer, BackOffice, Admin.\n\n" +
                    "**Demo giriş:** `admin` / `BankOps!2025` (tüm demo kullanıcılar aynı şifreyi kullanır).\n\n" +
                    "Para hareketi uçları idempotenttir: her istekte benzersiz bir `requestId` gönderin."
            });

            var jwtScheme = new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "`/api/v1/auth/login` ucundan alınan token'i girin (sadece token, 'Bearer' önekini yazmayın).",
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            };

            options.AddSecurityDefinition("Bearer", jwtScheme);
            options.AddSecurityRequirement(new OpenApiSecurityRequirement { [jwtScheme] = [] });

            options.CustomSchemaIds(type => type.FullName?.Replace('+', '.'));
            options.OperationFilter<ApiVersionParameterFilter>();
        });
}

/// <summary>
/// Rota sablonundaki <c>{version:apiVersion}</c> parametresini Swagger UI'da
/// varsayilan degeriyle doldurur; her istekte elle "1.0" yazmak gerekmez.
/// </summary>
internal sealed class ApiVersionParameterFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var versionParameter = operation.Parameters?
            .FirstOrDefault(p => string.Equals(p.Name, "version", StringComparison.OrdinalIgnoreCase));

        if (versionParameter is null) return;

        versionParameter.Description = "API sürümü.";
        versionParameter.Required = true;
        versionParameter.Schema.Default = new Microsoft.OpenApi.Any.OpenApiString("1.0");
        versionParameter.Schema.Example = new Microsoft.OpenApi.Any.OpenApiString("1.0");
    }
}

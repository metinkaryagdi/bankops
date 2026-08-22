using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BankOps.Modules.Compliance.Infrastructure.Persistence;

public sealed class ComplianceDbContextFactory : IDesignTimeDbContextFactory<ComplianceDbContext>
{
    public ComplianceDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("BANKOPS_DB")
                               ?? "Host=localhost;Port=5433;Database=bankops;Username=bankops;Password=bankops";

        var options = new DbContextOptionsBuilder<ComplianceDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsHistoryTable("__ef_migrations_history", ComplianceDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .Options;

        return new ComplianceDbContext(options);
    }
}

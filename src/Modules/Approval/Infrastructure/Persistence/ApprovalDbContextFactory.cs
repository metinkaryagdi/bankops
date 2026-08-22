using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BankOps.Modules.Approval.Infrastructure.Persistence;

public sealed class ApprovalDbContextFactory : IDesignTimeDbContextFactory<ApprovalDbContext>
{
    public ApprovalDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("BANKOPS_DB")
                               ?? "Host=localhost;Port=5433;Database=bankops;Username=bankops;Password=bankops";

        var options = new DbContextOptionsBuilder<ApprovalDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsHistoryTable("__ef_migrations_history", ApprovalDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .Options;

        return new ApprovalDbContext(options);
    }
}

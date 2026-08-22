using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BankOps.Modules.BatchOps.Infrastructure.Persistence;

public sealed class BatchOpsDbContextFactory : IDesignTimeDbContextFactory<BatchOpsDbContext>
{
    public BatchOpsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("BANKOPS_DB")
                               ?? "Host=localhost;Port=5433;Database=bankops;Username=bankops;Password=bankops";

        var options = new DbContextOptionsBuilder<BatchOpsDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsHistoryTable("__ef_migrations_history", BatchOpsDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .Options;

        return new BatchOpsDbContext(options);
    }
}

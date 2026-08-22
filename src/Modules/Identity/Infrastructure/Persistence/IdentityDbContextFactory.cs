using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BankOps.Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// <c>dotnet ef migrations add</c> icin design-time fabrika.
/// Baglanti dizesi <c>BANKOPS_DB</c> ortam degiskeninden okunur; yoksa yerel varsayilan kullanilir.
/// (Migration uretmek icin canli bir veritabani GEREKMEZ.)
/// </summary>
public sealed class IdentityDbContextFactory : IDesignTimeDbContextFactory<IdentityDbContext>
{
    public IdentityDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("BANKOPS_DB")
                               ?? "Host=localhost;Port=5433;Database=bankops;Username=bankops;Password=bankops";

        var options = new DbContextOptionsBuilder<IdentityDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql
                .MigrationsHistoryTable("__ef_migrations_history", IdentityDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .Options;

        return new IdentityDbContext(options);
    }
}

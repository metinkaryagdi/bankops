using Microsoft.EntityFrameworkCore;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// Yalnizca dispatcher'in ve emniyet subabinin kullandigi context.
/// <para>
/// Bir MODULE ait degildir: outbox paylasilan altyapidir, bu yuzden modul basina
/// tek DbContext kuralinin (ve mimari testin) kapsami disindadir. Migration'i da yoktur;
/// tablo <see cref="OutboxSchemaInitializer"/> tarafindan olusturulur.
/// </para>
/// </summary>
public sealed class OutboxDbContext(DbContextOptions<OutboxDbContext> options) : DbContext(options)
{
    public DbSet<OutboxMessage> Messages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// Outbox tablosunun EF eslemesi. TUM modul DbContext'lerine ayni esleme uygulanir —
/// boylece her modul, outbox satirini KENDI SaveChanges transaction'inda yazabilir.
/// <para>
/// <c>ExcludeFromMigrations</c> kritiktir: tablo modul migration'larina degil,
/// <see cref="OutboxSchemaInitializer"/>'a aittir. Aksi halde sekiz modul ayni tabloyu
/// sekiz kez olusturmaya calisirdi.
/// </para>
/// </summary>
internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable(OutboxSchema.TableName, OutboxSchema.SchemaName, table => table.ExcludeFromMigrations());

        builder.HasKey(message => message.Id);

        builder.Property(message => message.Id).HasColumnName("id");

        builder.Property(message => message.Sequence)
            .HasColumnName("sequence")
            .ValueGeneratedOnAdd();

        builder.Property(message => message.EventType).HasColumnName("event_type").IsRequired();
        builder.Property(message => message.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
        builder.Property(message => message.SourceModule).HasColumnName("source_module").IsRequired();
        builder.Property(message => message.CorrelationId).HasColumnName("correlation_id");
        builder.Property(message => message.OccurredAtUtc).HasColumnName("occurred_at_utc");
        builder.Property(message => message.Status).HasColumnName("status").HasConversion<int>();
        builder.Property(message => message.AttemptCount).HasColumnName("attempt_count");
        builder.Property(message => message.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc");
        builder.Property(message => message.ProcessedAtUtc).HasColumnName("processed_at_utc");
        builder.Property(message => message.LastError).HasColumnName("last_error");
    }
}

/// <summary>
/// Outbox eslemesini her modul DbContext'ine MERKEZI olarak enjekte eder.
/// <para>
/// Alternatif, sekiz <c>OnModelCreating</c> icine ayni satiri yazmakti; bu yol
/// "eklemeyi unutma" hatasini yapisal olarak imkansiz kilar.
/// </para>
/// </summary>
internal sealed class OutboxModelCustomizer(ModelCustomizerDependencies dependencies)
    : RelationalModelCustomizer(dependencies)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
    }
}

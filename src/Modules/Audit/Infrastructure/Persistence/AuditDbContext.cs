using BankOps.Modules.Audit.Domain;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Modules.Audit.Infrastructure.Persistence;

public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : DbContext(options)
{
    public const string Schema = BankOpsSchemas.Audit;

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new AuditLogEntryConfiguration());
        base.OnModelCreating(modelBuilder);
    }

    /// <summary>
    /// Uygulama katmanindaki ikinci savunma hatti: bu context uzerinden UPDATE/DELETE
    /// gonderilmesi denenirse kaydetme daha veritabanina gitmeden reddedilir.
    /// Asil koruma DB trigger'idir; burasi hatayi ERKEN ve ANLASILIR sekilde yakalar.
    /// </summary>
    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var illegal = ChangeTracker.Entries<AuditLogEntry>()
            .Where(e => e.State is EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (illegal.Count > 0)
        {
            throw new InvalidOperationException(
                "Audit kaydı değiştirilemez veya silinemez (append-only). " +
                $"Denenen işlem sayısı: {illegal.Count}.");
        }

        return base.SaveChangesAsync(cancellationToken);
    }
}

internal sealed class AuditLogEntryConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
    public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
    {
        builder.ToTable("audit_log");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedOnAdd();

        builder.Property(e => e.Module).HasMaxLength(32).IsRequired();
        builder.Property(e => e.EventType).HasMaxLength(128).IsRequired();
        builder.Property(e => e.Category).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.UserName).HasMaxLength(64);
        builder.Property(e => e.Role).HasMaxLength(32);
        builder.Property(e => e.EntityType).HasMaxLength(128);
        // Aksiyon kayitlari istek yolunu yazar; yolunda GUID olan uclar 64 karakteri asar.
        builder.Property(e => e.EntityId).HasMaxLength(256);
        builder.Property(e => e.DataJson).HasColumnType("jsonb");
        builder.Property(e => e.CorrelationId).HasMaxLength(64);
        builder.Property(e => e.IpAddress).HasMaxLength(45);
        builder.Property(e => e.Summary).HasMaxLength(500);

        builder.HasIndex(e => e.OccurredAtUtc);
        builder.HasIndex(e => new { e.Module, e.EventType });
        builder.HasIndex(e => e.UserId);
        builder.HasIndex(e => new { e.EntityType, e.EntityId });
        builder.HasIndex(e => e.CorrelationId);
    }
}

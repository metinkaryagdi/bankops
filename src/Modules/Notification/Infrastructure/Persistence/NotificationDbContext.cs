using BankOps.Modules.Notification.Domain;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Modules.Notification.Infrastructure.Persistence;

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public const string Schema = BankOpsSchemas.Notification;

    public DbSet<NotificationInboxItem> Inbox => Set<NotificationInboxItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new NotificationInboxItemConfiguration());
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class NotificationInboxItemConfiguration : IEntityTypeConfiguration<NotificationInboxItem>
{
    public void Configure(EntityTypeBuilder<NotificationInboxItem> builder)
    {
        builder.ToTable("notification_inbox");
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Ignore(i => i.IsRead);

        builder.Property(i => i.DedupeKey).HasMaxLength(160).IsRequired();
        builder.Property(i => i.Kind).HasMaxLength(64).IsRequired();
        builder.Property(i => i.Title).HasMaxLength(200).IsRequired();
        builder.Property(i => i.Body).HasMaxLength(2000).IsRequired();
        builder.Property(i => i.DeepLink).HasMaxLength(200);
        builder.Property(i => i.Severity).HasConversion<string>().HasMaxLength(10).IsRequired();

        // Gelen kutusu sorgusu daima "bu kullanicinin en yenileri" seklindedir.
        builder.HasIndex(i => new { i.UserId, i.CreatedAtUtc });

        // Okunmamis rozeti icin kismi indeks: tablo buyudukce okunmamislar azdir.
        builder.HasIndex(i => new { i.UserId, i.ReadAtUtc })
            .HasFilter("read_at_utc is null")
            .HasDatabaseName("ix_notification_inbox_unread");

        // Ayni olay ikinci kez teslim edilirse ikinci satir OLUSAMAZ.
        // Uygulama tarafinda da kontrol var; bu, kontrolun atlandigi durumdaki son savunma hatti.
        builder.HasIndex(i => new { i.UserId, i.DedupeKey })
            .IsUnique()
            .HasDatabaseName("ux_notification_inbox_dedupe");
    }
}

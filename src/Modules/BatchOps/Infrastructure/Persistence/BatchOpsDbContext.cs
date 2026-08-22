using BankOps.Modules.BatchOps.Domain;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Modules.BatchOps.Infrastructure.Persistence;

public sealed class BatchOpsDbContext(DbContextOptions<BatchOpsDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public const string Schema = BankOpsSchemas.BatchOps;

    public DbSet<EndOfDayRun> Runs => Set<EndOfDayRun>();

    public DbSet<EndOfDayStep> Steps => Set<EndOfDayStep>();

    public DbSet<DailySummaryReport> Reports => Set<DailySummaryReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new EndOfDayRunConfiguration());
        modelBuilder.ApplyConfiguration(new EndOfDayStepConfiguration());
        modelBuilder.ApplyConfiguration(new DailySummaryReportConfiguration());
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class EndOfDayRunConfiguration : IEntityTypeConfiguration<EndOfDayRun>
{
    public void Configure(EntityTypeBuilder<EndOfDayRun> builder)
    {
        builder.ToTable("end_of_day_runs");
        builder.HasKey(r => r.Id);

        // Kimlikler DOMAIN tarafindan uretilir, veritabani tarafindan degil.
        // Bu bilgi verilmezse EF, dolu bir Guid gordugunde entity'yi "mevcut kayit" sayip
        // INSERT yerine UPDATE uretir ve 0 satir etkilendigi icin concurrency hatasi firlatir.
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Ignore(r => r.DomainEvents);
        builder.Ignore(r => r.Duration);

        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(30).IsRequired();

        builder.HasMany(r => r.Steps)
            .WithOne()
            .HasForeignKey(s => s.RunId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(r => r.Steps).UsePropertyAccessMode(PropertyAccessMode.Field);

        // Ayni is gunu icin ikinci bir "Running" calisma baslatilamaz.
        builder.HasIndex(r => new { r.BusinessDate, r.Status });
    }
}

internal sealed class EndOfDayStepConfiguration : IEntityTypeConfiguration<EndOfDayStep>
{
    public void Configure(EntityTypeBuilder<EndOfDayStep> builder)
    {
        builder.ToTable("end_of_day_steps");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();

        builder.Property(s => s.Name).HasMaxLength(100).IsRequired();
        builder.Property(s => s.Outcome).HasMaxLength(2000).IsRequired();

        builder.HasIndex(s => new { s.RunId, s.Sequence });
    }
}

internal sealed class DailySummaryReportConfiguration : IEntityTypeConfiguration<DailySummaryReport>
{
    public void Configure(EntityTypeBuilder<DailySummaryReport> builder)
    {
        builder.ToTable("daily_summary_reports");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Ignore(r => r.IsClean);

        builder.Property(r => r.Currency).HasMaxLength(3).IsRequired();
        builder.Property(r => r.DetailsJson).HasColumnType("jsonb");
        builder.Property(r => r.TotalDebits).HasPrecision(20, 2);
        builder.Property(r => r.TotalCredits).HasPrecision(20, 2);
        builder.Property(r => r.InterestAccrued).HasPrecision(20, 2);

        builder.HasIndex(r => r.BusinessDate);
    }
}

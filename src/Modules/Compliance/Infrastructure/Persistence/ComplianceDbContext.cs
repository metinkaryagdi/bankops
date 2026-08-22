using BankOps.Modules.Compliance.Domain;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Modules.Compliance.Infrastructure.Persistence;

public sealed class ComplianceDbContext(DbContextOptions<ComplianceDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public const string Schema = BankOpsSchemas.Compliance;

    public DbSet<SuspiciousActivityCase> Cases => Set<SuspiciousActivityCase>();

    public DbSet<TransactionObservation> Observations => Set<TransactionObservation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new SuspiciousActivityCaseConfiguration());
        modelBuilder.ApplyConfiguration(new TransactionObservationConfiguration());
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class SuspiciousActivityCaseConfiguration : IEntityTypeConfiguration<SuspiciousActivityCase>
{
    public void Configure(EntityTypeBuilder<SuspiciousActivityCase> builder)
    {
        builder.ToTable("suspicious_activity_cases");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Ignore(c => c.DomainEvents);
        builder.Ignore(c => c.IsOpen);

        builder.Property(c => c.CaseNumber).HasMaxLength(32).IsRequired();
        builder.Property(c => c.AccountNumber).HasMaxLength(34).IsRequired();
        builder.Property(c => c.RuleCode).HasMaxLength(64).IsRequired();
        builder.Property(c => c.RuleName).HasMaxLength(200).IsRequired();
        builder.Property(c => c.Description).HasMaxLength(1000).IsRequired();
        builder.Property(c => c.ReviewNotes).HasMaxLength(4000);
        builder.Property(c => c.Currency).HasMaxLength(3).IsRequired();
        builder.Property(c => c.Amount).HasPrecision(18, 2);
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.Severity).HasConversion<string>().HasMaxLength(10).IsRequired();

        builder.Property<uint>("Version").IsRowVersion();

        builder.HasIndex(c => c.CaseNumber).IsUnique();
        builder.HasIndex(c => new { c.Status, c.Severity });
        builder.HasIndex(c => c.AccountId);

        // Ayni hesap + ayni kural icin ACIK ikinci bir kayit acilmasini engeller:
        // gurultuyu azaltir, uyum uzmanini ayni bulguyla tekrar tekrar mesgul etmez.
        builder.HasIndex(c => new { c.AccountId, c.RuleCode, c.Status })
            .HasDatabaseName("ix_compliance_cases_dedupe");
    }
}

internal sealed class TransactionObservationConfiguration : IEntityTypeConfiguration<TransactionObservation>
{
    public void Configure(EntityTypeBuilder<TransactionObservation> builder)
    {
        builder.ToTable("transaction_observations");
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Ignore(o => o.IsOutgoing);

        builder.Property(o => o.AccountNumber).HasMaxLength(34).IsRequired();
        builder.Property(o => o.Currency).HasMaxLength(3).IsRequired();
        builder.Property(o => o.Amount).HasPrecision(18, 2);
        builder.Property(o => o.BalanceAfter).HasPrecision(18, 2);
        builder.Property(o => o.Direction).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(o => o.MovementType).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.HasIndex(o => new { o.AccountId, o.OccurredAtUtc });
        builder.HasIndex(o => new { o.AccountId, o.BusinessDate });

        // Ayni hareket iki kez islenirse (event yeniden teslim) ikinci kayit reddedilir.
        builder.HasIndex(o => new { o.TransactionId, o.AccountId, o.Direction }).IsUnique();
    }
}

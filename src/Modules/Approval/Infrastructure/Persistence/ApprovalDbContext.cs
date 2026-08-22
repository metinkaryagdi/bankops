using BankOps.Modules.Approval.Domain;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Modules.Approval.Infrastructure.Persistence;

public sealed class ApprovalDbContext(DbContextOptions<ApprovalDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public const string Schema = BankOpsSchemas.Approval;

    public DbSet<ApprovalRequest> Requests => Set<ApprovalRequest>();

    public DbSet<ApprovalRule> Rules => Set<ApprovalRule>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new ApprovalRequestConfiguration());
        modelBuilder.ApplyConfiguration(new ApprovalRuleConfiguration());
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class ApprovalRequestConfiguration : IEntityTypeConfiguration<ApprovalRequest>
{
    public void Configure(EntityTypeBuilder<ApprovalRequest> builder)
    {
        builder.ToTable("approval_requests");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Ignore(r => r.DomainEvents);

        builder.Property(r => r.RequestType).HasMaxLength(100).IsRequired();
        builder.Property(r => r.Summary).HasMaxLength(500).IsRequired();
        builder.Property(r => r.PayloadJson).HasColumnType("jsonb").IsRequired();
        builder.Property(r => r.MakerRole).HasMaxLength(32).IsRequired();
        builder.Property(r => r.CheckerRole).HasMaxLength(32);
        builder.Property(r => r.RequiredRole).HasMaxLength(32).IsRequired();
        builder.Property(r => r.MatchedRuleCode).HasMaxLength(64);
        builder.Property(r => r.IdempotencyKey).HasMaxLength(128);
        builder.Property(r => r.Currency).HasMaxLength(3).IsRequired();
        builder.Property(r => r.Amount).HasPrecision(18, 2);
        builder.Property(r => r.DecisionComment).HasMaxLength(1000);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        // Iki mudurun ayni talebi ayni anda karara baglamasini engeller.
        // Npgsql, uint tipli bir row-version shadow property'sini PostgreSQL'in sistem sutunu
        // xmin'e esler; ekstra sutun acmadan optimistic concurrency saglanir.
        builder.Property<uint>("Version").IsRowVersion();

        builder.HasIndex(r => new { r.Status, r.RequiredRole, r.BranchId })
            .HasDatabaseName("ix_approval_requests_queue");

        builder.HasIndex(r => r.ReferenceId);

        // Ayni idempotency anahtariyla ikinci bir talep acilamaz (tekrar gonderim korumasi).
        builder.HasIndex(r => new { r.RequestType, r.IdempotencyKey })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL");
    }
}

internal sealed class ApprovalRuleConfiguration : IEntityTypeConfiguration<ApprovalRule>
{
    public void Configure(EntityTypeBuilder<ApprovalRule> builder)
    {
        builder.ToTable("approval_rules");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Ignore(r => r.DomainEvents);

        builder.Property(r => r.Code).HasMaxLength(64).IsRequired();
        builder.Property(r => r.RequestType).HasMaxLength(100).IsRequired();
        builder.Property(r => r.RequiredRole).HasMaxLength(32).IsRequired();
        builder.Property(r => r.Currency).HasMaxLength(3).IsRequired();
        builder.Property(r => r.Description).HasMaxLength(500);
        builder.Property(r => r.MinAmount).HasPrecision(18, 2);

        builder.HasIndex(r => r.Code).IsUnique();
        builder.HasIndex(r => new { r.RequestType, r.IsActive });
    }
}

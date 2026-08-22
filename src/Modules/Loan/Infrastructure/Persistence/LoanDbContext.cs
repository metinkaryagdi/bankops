using BankOps.Modules.Loan.Domain;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Modules.Loan.Infrastructure.Persistence;

public sealed class LoanDbContext(DbContextOptions<LoanDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public const string Schema = BankOpsSchemas.Loan;

    public DbSet<LoanApplication> Applications => Set<LoanApplication>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new LoanApplicationConfiguration());
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class LoanApplicationConfiguration : IEntityTypeConfiguration<LoanApplication>
{
    public void Configure(EntityTypeBuilder<LoanApplication> builder)
    {
        builder.ToTable("loan_applications");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Ignore(a => a.DomainEvents);

        // Hesaplanan alanlar veritabanina yazilmaz — turetilebilir veriyi saklamiyoruz.
        builder.Ignore(a => a.MonthlyInstallment);
        builder.Ignore(a => a.TotalRepayment);

        builder.Property(a => a.ApplicationNumber).HasMaxLength(32).IsRequired();
        builder.Property(a => a.CustomerName).HasMaxLength(200).IsRequired();
        builder.Property(a => a.CustomerNationalId).HasMaxLength(20).IsRequired();
        builder.Property(a => a.Currency).HasMaxLength(3).IsRequired();
        builder.Property(a => a.Purpose).HasMaxLength(500);
        builder.Property(a => a.RiskGrade).HasMaxLength(2);
        builder.Property(a => a.ScoringStrategy).HasMaxLength(64);
        builder.Property(a => a.ScoringReasonsJson).HasColumnType("jsonb");
        builder.Property(a => a.DecisionReason).HasMaxLength(1000);
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.Property(a => a.RequestedAmount).HasPrecision(18, 2);
        builder.Property(a => a.MonthlyIncome).HasPrecision(18, 2);
        builder.Property(a => a.ExistingMonthlyDebt).HasPrecision(18, 2);
        builder.Property(a => a.AnnualInterestRatePercent).HasPrecision(6, 2);
        builder.Property(a => a.DebtToIncomeRatio).HasPrecision(9, 4);

        builder.Property<uint>("Version").IsRowVersion();

        builder.HasIndex(a => a.ApplicationNumber).IsUnique();
        builder.HasIndex(a => new { a.Status, a.BranchId });
        builder.HasIndex(a => a.ApprovalRequestId);
    }
}

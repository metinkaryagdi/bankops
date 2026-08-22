using BankOps.Modules.Identity.Domain;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BankOps.Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// Identity modulunun persistence siniri. Schema: <c>identity</c>.
/// Baska bir modul bu tipi ENJEKTE EDEMEZ (mimari testle dogrulanir).
/// </summary>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public const string Schema = BankOpsSchemas.Identity;

    public DbSet<User> Users => Set<User>();

    public DbSet<Branch> Branches => Set<Branch>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new BranchConfiguration());
        modelBuilder.ApplyConfiguration(new RefreshTokenConfiguration());
        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>
/// KARAR NOTU — refresh token'lar neden <c>identity</c> schema'sinda?
/// <para>
/// Bilet bir kimlik bilgisidir ve sahibi Identity modulududur; baska hicbir modul onu
/// gormemeli, sorgulamamalidir. Ayri bir schema (ornegin <c>auth</c>) acmak, tek bir
/// modulun verisini modulun disina tasimak olurdu — modul sinirinin persistence sinirina
/// esit olmasi bu projenin temel kurali.
/// </para>
/// </summary>
internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("refresh_tokens");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();

        // Base64 SHA-256 daima 44 karakter; alan yine de token'in kendisini tutacak
        // kadar genis DEGIL — ham deger buraya asla yazilmaz.
        builder.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
        builder.Property(t => t.CreatedByIp).HasMaxLength(64);
        builder.Property(t => t.RevokedReason).HasMaxLength(64);

        // Yenileme yolu tek bir indeksli aramadir: ozet benzersizdir.
        builder.HasIndex(t => t.TokenHash).IsUnique();

        // "Bu kullanicinin aktif biletleri" sorgusu sifre degisiminde ve yeniden
        // kullanim tespitinde calisir.
        builder.HasIndex(t => new { t.UserId, t.ExpiresAtUtc });

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Id).ValueGeneratedNever();
        builder.Ignore(u => u.DomainEvents);

        builder.Property(u => u.UserName).HasMaxLength(64).IsRequired();
        builder.Property(u => u.Email).HasMaxLength(256).IsRequired();
        builder.Property(u => u.FullName).HasMaxLength(200).IsRequired();
        builder.Property(u => u.PasswordHash).HasMaxLength(512).IsRequired();
        builder.Property(u => u.Role).HasMaxLength(32).IsRequired();

        builder.HasIndex(u => u.UserName).IsUnique();
        builder.HasIndex(u => u.Email).IsUnique();
        builder.HasIndex(u => new { u.Role, u.BranchId });

        builder.HasOne<Branch>()
            .WithMany()
            .HasForeignKey(u => u.BranchId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BranchConfiguration : IEntityTypeConfiguration<Branch>
{
    public void Configure(EntityTypeBuilder<Branch> builder)
    {
        builder.ToTable("branches");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Ignore(b => b.DomainEvents);

        builder.Property(b => b.Code).HasMaxLength(10).IsRequired();
        builder.Property(b => b.Name).HasMaxLength(200).IsRequired();
        builder.Property(b => b.City).HasMaxLength(100).IsRequired();

        builder.HasIndex(b => b.Code).IsUnique();
    }
}

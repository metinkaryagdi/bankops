namespace BankOps.Shared.Contracts.Identity;

/// <summary>
/// Identity modulunun disariya actigi salt-okunur kullanici/sube dizini.
/// Approval motoru maker≠checker kontrolu, Notification hedef kitle secimi icin kullanir.
/// Sifre, hash, token gibi hassas alanlar BU SOZLESMEDE YER ALMAZ.
/// </summary>
public interface IUserDirectory
{
    Task<UserInfo?> FindByIdAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UserInfo>> FindByRoleAsync(
        string role,
        Guid? branchId = null,
        CancellationToken cancellationToken = default);

    Task<BranchInfo?> FindBranchAsync(Guid branchId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BranchInfo>> ListBranchesAsync(CancellationToken cancellationToken = default);
}

public sealed record UserInfo(
    Guid UserId,
    string UserName,
    string FullName,
    string Role,
    Guid? BranchId,
    bool IsActive);

public sealed record BranchInfo(
    Guid BranchId,
    string Code,
    string Name,
    string City,
    bool IsActive);

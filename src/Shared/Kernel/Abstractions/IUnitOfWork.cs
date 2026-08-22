namespace BankOps.Shared.Kernel.Abstractions;

/// <summary>
/// Modulun kendi persistence sinirini temsil eder. Her modul kendi UoW'unu kaydeder;
/// bir modul baska bir modulun UoW'unu ENJEKTE EDEMEZ (mimari testle dogrulanir).
/// </summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

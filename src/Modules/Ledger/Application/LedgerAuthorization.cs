using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Ledger.Application;

/// <summary>
/// Sube bazli erisim kurallari. ASP.NET policy'leri "hangi rol bu ucu cagirabilir"i belirler;
/// burasi "bu rol BU HESABA dokunabilir mi"yi belirler. Ikisi farkli sorulardir.
/// </summary>
internal static class LedgerAuthorization
{
    public static Result EnsureBranchAccess(ICurrentUser currentUser, Guid accountBranchId)
    {
        // Merkezi roller tum subelere erisir.
        if (currentUser.IsInRole(BankOpsRoles.Admin, BankOpsRoles.ComplianceOfficer, BankOpsRoles.BackOffice, BankOpsRoles.System))
            return Result.Success();

        if (currentUser.BranchId is null)
        {
            return Result.Failure(Error.Forbidden(
                "ledger.branch.unassigned", "Kullaniciya sube atanmamis; hesap islemi yapilamaz."));
        }

        if (currentUser.BranchId != accountBranchId)
        {
            return Result.Failure(Error.Forbidden(
                "ledger.branch.mismatch", "Bu hesap baska bir subeye ait; islem yetkiniz yok."));
        }

        return Result.Success();
    }
}

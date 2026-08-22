namespace BankOps.Shared.Kernel.Abstractions;

public static class BankOpsRoles
{
    public const string Teller = nameof(Teller);
    public const string LoanOfficer = nameof(LoanOfficer);
    public const string BranchManager = nameof(BranchManager);
    public const string ComplianceOfficer = nameof(ComplianceOfficer);
    public const string BackOffice = nameof(BackOffice);
    public const string Admin = nameof(Admin);

    /// <summary>Sadece batch/job baglamı. Kullaniciya atanamaz.</summary>
    public const string System = nameof(System);

    public static readonly string[] All =
    [
        Teller, LoanOfficer, BranchManager, ComplianceOfficer, BackOffice, Admin
    ];

    public static bool IsAssignable(string role) => All.Contains(role, StringComparer.Ordinal);
}

public static class BankOpsPolicies
{
    public const string TellerOperations = "policy:teller-operations";
    public const string LoanOperations = "policy:loan-operations";
    public const string ApprovalDecision = "policy:approval-decision";
    public const string ComplianceReview = "policy:compliance-review";
    public const string BackOfficeOperations = "policy:backoffice-operations";
    public const string AuditRead = "policy:audit-read";
    public const string AdminOnly = "policy:admin-only";
}

/// <summary>
/// Rate limiting politika adlari.
/// <para>
/// Isimler Kernel'de yasar cunku politikayi KURAN yer (kompozisyon koku) ile UYGULAYAN yer
/// (modul controller'i) farklidir ve birbirini tanimaz. Kernel yalnizca sabit metni tasir;
/// <c>System.Threading.RateLimiting</c> bagimliligi burada YOKTUR.
/// </para>
/// </summary>
public static class BankOpsRateLimits
{
    /// <summary>Giris ucu — kaba kuvvet ve sifre hash'i (PBKDF2) uzerinden CPU tuketimi hedefli.</summary>
    public const string Authentication = "ratelimit:authentication";

    /// <summary>Para hareketi uclari — kullanici basina, gise temposuna gore.</summary>
    public const string MoneyMovement = "ratelimit:money-movement";
}

public static class BankOpsClaims
{
    public const string UserId = "sub";
    public const string UserName = "preferred_username";
    public const string Role = "role";
    public const string BranchId = "branch_id";
    public const string BranchCode = "branch_code";
    public const string FullName = "name";
}

/// <summary>Tek veritabani, modul basina schema. Ileride ayri servise cikarma opsiyonunu acik tutar.</summary>
public static class BankOpsSchemas
{
    public const string Identity = "identity";
    public const string Ledger = "ledger";
    public const string Loan = "loan";
    public const string Approval = "approval";
    public const string Compliance = "compliance";
    public const string BatchOps = "batchops";
    public const string Audit = "audit";
    public const string Notification = "notification";
}

public static class BankOpsModules
{
    public const string Identity = nameof(Identity);
    public const string Ledger = nameof(Ledger);
    public const string Loan = nameof(Loan);
    public const string Approval = nameof(Approval);
    public const string Compliance = nameof(Compliance);
    public const string BatchOps = nameof(BatchOps);
    public const string Audit = nameof(Audit);
    public const string Notification = nameof(Notification);
}

using System.Reflection;
using BankOps.Shared.Kernel.Modularity;
using FluentAssertions;
using NetArchTest.Rules;

namespace BankOps.ArchitectureTests;

/// <summary>
/// MODUL SINIRLARININ OTOMATIK BEKCISI.
/// <para>
/// Modular monolith'in en buyuk riski, sinirin zamanla asinmasidir: birisi "sadece bu sefer"
/// diye baska bir modulun DbContext'ini enjekte eder ve alti ay sonra proje bir "big ball of mud"
/// olur. Bu testler o ani derleme/CI seviyesinde yakalar.
/// </para>
/// </summary>
public sealed class ModuleBoundaryTests
{
    /// <summary>Modulun adi -> assembly'si.</summary>
    public static readonly IReadOnlyDictionary<string, Assembly> ModuleAssemblies = new Dictionary<string, Assembly>
    {
        ["Identity"] = typeof(Modules.Identity.IdentityModule).Assembly,
        ["Ledger"] = typeof(Modules.Ledger.LedgerModule).Assembly,
        ["Approval"] = typeof(Modules.Approval.ApprovalModule).Assembly,
        ["Loan"] = typeof(Modules.Loan.LoanModule).Assembly,
        ["Compliance"] = typeof(Modules.Compliance.ComplianceModule).Assembly,
        ["BatchOps"] = typeof(Modules.BatchOps.BatchOpsModule).Assembly,
        ["Audit"] = typeof(Modules.Audit.AuditModule).Assembly,
        ["Notification"] = typeof(Modules.Notification.NotificationModule).Assembly
    };

    public static TheoryData<string, string> ModulePairs()
    {
        var data = new TheoryData<string, string>();

        foreach (var source in ModuleAssemblies.Keys)
        {
            foreach (var target in ModuleAssemblies.Keys.Where(t => t != source))
            {
                data.Add(source, target);
            }
        }

        return data;
    }

    public static TheoryData<string> ModuleNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in ModuleAssemblies.Keys) data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(ModulePairs))]
    public void Bir_modul_baska_bir_modulun_ic_namespace_ine_referans_veremez(string source, string target)
    {
        var sourceAssembly = ModuleAssemblies[source];

        var result = Types.InAssembly(sourceAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                $"BankOps.Modules.{target}.Domain",
                $"BankOps.Modules.{target}.Application",
                $"BankOps.Modules.{target}.Infrastructure",
                $"BankOps.Modules.{target}.Api")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            $"'{source}' modülü '{target}' modülünün iç yapısına erişemez. " +
            $"Modüller arası tek yasal yol BankOps.Shared.Contracts'tir. " +
            $"İhlal eden tipler: {Describe(result)}");
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Modulun_domain_katmani_altyapiya_bagimli_olamaz(string moduleName)
    {
        var assembly = ModuleAssemblies[moduleName];

        var result = Types.InAssembly(assembly)
            .That().ResideInNamespaceStartingWith($"BankOps.Modules.{moduleName}.Domain")
            .ShouldNot()
            .HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore",
                "Marten",
                "Npgsql",
                "Microsoft.AspNetCore",
                "Quartz")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            $"'{moduleName}.Domain' saf iş kuralları içermelidir; veritabanı veya web altyapısı bilmemelidir. " +
            $"İhlal eden tipler: {Describe(result)}");
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Modulun_domain_katmani_kendi_ust_katmanlarina_bagimli_olamaz(string moduleName)
    {
        var assembly = ModuleAssemblies[moduleName];

        var result = Types.InAssembly(assembly)
            .That().ResideInNamespaceStartingWith($"BankOps.Modules.{moduleName}.Domain")
            .ShouldNot()
            .HaveDependencyOnAny(
                $"BankOps.Modules.{moduleName}.Application",
                $"BankOps.Modules.{moduleName}.Infrastructure",
                $"BankOps.Modules.{moduleName}.Api")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            $"Bağımlılık yönü her zaman İÇE doğrudur: Api -> Application -> Domain. " +
            $"İhlal eden tipler: {Describe(result)}");
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Her_modul_tek_bir_IModule_giris_noktasi_ilan_eder(string moduleName)
    {
        var assembly = ModuleAssemblies[moduleName];

        var modules = assembly.GetTypes()
            .Where(t => typeof(IModule).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false })
            .ToList();

        modules.Should().ContainSingle(
            $"'{moduleName}' modülü host'a tek bir kayıt noktası sunmalıdır.");

        modules[0].IsPublic.Should().BeTrue("host modülü örnekleyebilmelidir.");
    }

    private static string Describe(TestResult result) =>
        result.FailingTypeNames is null or [] ? "-" : string.Join(", ", result.FailingTypeNames);
}

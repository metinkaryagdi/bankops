using System.Reflection;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NetArchTest.Rules;

namespace BankOps.ArchitectureTests;

public sealed class ContractAndLayeringTests
{
    private static readonly Assembly ContractsAssembly = typeof(Shared.Contracts.Ledger.ILedgerService).Assembly;
    private static readonly Assembly KernelAssembly = typeof(Result).Assembly;

    [Fact]
    public void Contracts_hicbir_modul_projesine_bagimli_olamaz()
    {
        var result = Types.InAssembly(ContractsAssembly)
            .ShouldNot()
            .HaveDependencyOn("BankOps.Modules")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Sozlesme katmani implementasyonu tanimaz; tersi olsaydi sozlesme bir bagimlilik dugumu olurdu.");
    }

    [Fact]
    public void Contracts_altyapi_kutuphanelerine_bagimli_olamaz()
    {
        var result = Types.InAssembly(ContractsAssembly)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Marten", "Npgsql", "Quartz")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Sozlesmeler saf veri ve arayuz olmalidir ki bir modul ayri servise cikarildiginda " +
            "istemci paketine oldugu gibi donusebilsin.");
    }

    [Fact]
    public void Kernel_saf_kalir_ve_altyapi_tanimaz()
    {
        var result = Types.InAssembly(KernelAssembly)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Marten", "Npgsql", "Microsoft.AspNetCore", "Quartz")
            .GetResult();

        result.IsSuccessful.Should().BeTrue("Kernel tum modullerin ortak dilidir; altyapi secimine bulasamaz.");
    }

    [Fact]
    public void Integration_event_ler_yalnizca_Contracts_icinde_tanimlanabilir()
    {
        var offenders = ModuleBoundaryTests.ModuleAssemblies.Values
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => typeof(IIntegrationEvent).IsAssignableFrom(type)
                           && type is { IsAbstract: false, IsInterface: false })
            .Select(type => type.FullName)
            .ToList();

        offenders.Should().BeEmpty(
            "Bir integration event modul icinde tanimlanirsa, onu dinleyen modul o modulu " +
            "referans almak zorunda kalir ve sinir delinir. Tum integration event'ler " +
            "BankOps.Shared.Contracts icinde yasar.");
    }

    [Fact]
    public void DbContext_ler_yalnizca_kendi_modulunun_Infrastructure_katmaninda_olabilir()
    {
        foreach (var (moduleName, assembly) in ModuleBoundaryTests.ModuleAssemblies)
        {
            var contexts = assembly.GetTypes()
                .Where(type => typeof(DbContext).IsAssignableFrom(type) && !type.IsAbstract)
                .ToList();

            foreach (var context in contexts)
            {
                context.Namespace.Should().StartWith(
                    $"BankOps.Modules.{moduleName}.Infrastructure",
                    $"'{context.Name}' persistence detayidir ve Infrastructure disina cikamaz.");
            }

            contexts.Should().HaveCountLessThanOrEqualTo(1,
                $"'{moduleName}' modulu tek bir persistence sinirina sahip olmalidir.");
        }
    }

    [Fact]
    public void Controller_lar_modulun_Api_katmaninda_ve_sealed_olmalidir()
    {
        foreach (var (moduleName, assembly) in ModuleBoundaryTests.ModuleAssemblies)
        {
            var controllers = assembly.GetTypes()
                .Where(type => type.Name.EndsWith("Controller", StringComparison.Ordinal) && !type.IsAbstract)
                .ToList();

            foreach (var controller in controllers)
            {
                controller.Namespace.Should().StartWith(
                    $"BankOps.Modules.{moduleName}.Api",
                    $"'{controller.Name}' modulun disa acilan yuzeyidir, Api klasorunde durmalidir.");

                controller.IsSealed.Should().BeTrue(
                    $"'{controller.Name}' miras alinmak icin tasarlanmadi.");
            }
        }
    }

    [Fact]
    public void Aggregate_ler_disaridan_degistirilebilir_property_acamaz()
    {
        var aggregateTypes = ModuleBoundaryTests.ModuleAssemblies.Values
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.BaseType is { IsGenericType: true }
                           && type.BaseType.GetGenericTypeDefinition() == typeof(AggregateRoot<>))
            .ToList();

        aggregateTypes.Should().NotBeEmpty("en az bir aggregate bulunmali, aksi halde test anlamsizdir.");

        var offenders = aggregateTypes
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.SetMethod is { IsPublic: true })
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToList();

        offenders.Should().BeEmpty(
            "Aggregate durumu yalnizca kendi metotlariyla degisir; public setter is kurallarini bypass eder.");
    }
}

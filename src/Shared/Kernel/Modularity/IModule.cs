using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Shared.Kernel.Modularity;

/// <summary>
/// Her modulun host'a acilan TEK giris noktasi. Host modulun ic tiplerini bilmez;
/// sadece bu arayuzu cagirir. Modul ekleme/cikarma = tek satir degisiklik.
/// </summary>
public interface IModule
{
    /// <summary>Modul adi — <see cref="Abstractions.BankOpsModules"/> sabitleriyle ayni.</summary>
    string Name { get; }

    /// <summary>Modulun PostgreSQL schema adi.</summary>
    string Schema { get; }

    /// <summary>MediatR handler/validator taramasi ve controller kesfi icin.</summary>
    Assembly Assembly => GetType().Assembly;

    void RegisterServices(IServiceCollection services, IConfiguration configuration);

    /// <summary>Uygulama ayaga kalkarken calisir: migration, seed, projection kaydi vb.</summary>
    Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken) => Task.CompletedTask;
}

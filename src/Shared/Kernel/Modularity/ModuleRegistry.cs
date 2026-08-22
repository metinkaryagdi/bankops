using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Shared.Kernel.Modularity;

/// <summary>
/// Host'un tuttugu modul listesi. Kayit sirasi onemsizdir; moduller birbirine
/// dogrudan bagli olmadigi icin baslangicta bir bagimlilik grafigi cozulmez.
/// </summary>
public sealed class ModuleRegistry
{
    private readonly List<IModule> _modules = [];

    public IReadOnlyList<IModule> Modules => _modules;

    public ModuleRegistry Add(IModule module)
    {
        if (_modules.Any(m => string.Equals(m.Name, module.Name, StringComparison.Ordinal)))
            throw new InvalidOperationException($"'{module.Name}' modulu zaten kayitli.");

        _modules.Add(module);
        return this;
    }

    public void RegisterAll(IServiceCollection services, IConfiguration configuration)
    {
        foreach (var module in _modules)
        {
            module.RegisterServices(services, configuration);
        }
    }

    public async Task InitializeAllAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        foreach (var module in _modules)
        {
            await module.InitializeAsync(serviceProvider, cancellationToken);
        }
    }
}

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Autobots.Data.Storage;

public static class StorageExtensions
{
    /// <summary>Adds the object store. The disk provider keeps the files under <c>DATA_DIR</c>.</summary>
    public static IServiceCollection AddObjectStore(this IServiceCollection services)
    {
        services.TryAddSingleton<IObjectStore>(sp => new DiskObjectStore(
            sp.GetRequiredService<IConfiguration>()["DATA_DIR"] ?? throw new InvalidOperationException("DATA_DIR is not set.")));
        return services;
    }
}

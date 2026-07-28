using Contentverse.Modules.Repository;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Contentverse.Infrastructure.Storage;

public static class StorageRegistration
{
    public static IServiceCollection AddContentverseObjectStorage(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new StorageOptions();
        configuration.GetSection(StorageOptions.SectionName).Bind(options);
        if (!string.Equals(options.Provider, "Filesystem", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only the Filesystem provider is implemented in this increment. S3/MinIO uses the same object contract and is the next provider.");
        if (string.IsNullOrWhiteSpace(options.CurrentKeyId)) throw new InvalidOperationException("Storage:CurrentKeyId is required.");
        if (!options.EncryptionKeys.ContainsKey(options.CurrentKeyId)) throw new InvalidOperationException("The current storage encryption key is not configured.");
        services.AddSingleton(options);
        services.AddSingleton<IObjectEncryptionKeyProvider, ConfigurationObjectEncryptionKeyProvider>();
        services.AddSingleton<IEncryptedObjectStore, EncryptedFilesystemObjectStore>();
        services.AddScoped<IDocumentContentService, DocumentContentService>();
        return services;
    }
}

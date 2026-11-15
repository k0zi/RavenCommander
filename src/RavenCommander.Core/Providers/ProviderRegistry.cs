using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Providers;

public sealed class ProviderRegistry
{
    private readonly Dictionary<ProviderId, IFileSystemProvider> _providers = [];

    public void Register(IFileSystemProvider provider) => _providers[provider.Id] = provider;

    public IFileSystemProvider Get(ProviderId id) =>
        _providers.TryGetValue(id, out var p) ? p : throw new KeyNotFoundException($"No provider registered for '{id}'.");

    public IFileSystemProvider Get(Location location) => Get(location.Provider);
}

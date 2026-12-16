using Gateway.Core.Models;
using Gateway.Core.Ports;

using Microsoft.Extensions.Caching.Hybrid;

namespace Gateway.Infrastructure.Caching;

public sealed class HybridPersonCache(HybridCache cache) : IPersonCache
{
    private static readonly HybridCacheEntryOptions Options = new()
    {
        Expiration = TimeSpan.FromMinutes(15),
        LocalCacheExpiration = TimeSpan.FromMinutes(15)
    };

    private static readonly HybridCacheEntryOptions ReadOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(15),
        LocalCacheExpiration = TimeSpan.FromMinutes(15),
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite
    };

    public async Task<CachedPersonData?> GetAsync(string consumerPersonId, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync<CachedPersonData?>(
            Key(consumerPersonId),
            _ => ValueTask.FromResult<CachedPersonData?>(null),
            ReadOptions,
            cancellationToken: cancellationToken);

    public async Task SetAsync(
        string consumerPersonId,
        CachedPersonData data,
        CancellationToken cancellationToken) =>
        await cache.SetAsync(Key(consumerPersonId), data, Options, cancellationToken: cancellationToken);

    public async Task RemoveAsync(string consumerPersonId, CancellationToken cancellationToken) =>
        await cache.RemoveAsync(Key(consumerPersonId), cancellationToken);

    private static string Key(string consumerPersonId) => $"person:{consumerPersonId}";
}
using Gateway.Core.Models;
using Gateway.Core.Ports;
using Gateway.Core.Upstream;

namespace Gateway.Core.Services;

public sealed class PersonQueryService(
    IPersonDirectory directory,
    IEntitlementStore entitlements,
    IUpstreamRecordSource upstream,
    IPersonCache cache,
    TimeProvider timeProvider,
    TimeSpan? freshTtl = null)
{
    private readonly TimeSpan _freshTtl = freshTtl ?? TimeSpan.FromSeconds(60);

    public async Task<PersonReadResult?> GetPersonAsync(
        string clientId,
        string consumerPersonId,
        CancellationToken cancellationToken)
    {
        if (!await entitlements.IsEntitledAsync(clientId, consumerPersonId, cancellationToken))
        {
            return null;
        }

        var cached = await cache.GetAsync(consumerPersonId, cancellationToken);
        if (cached is not null && timeProvider.GetUtcNow() - cached.FetchedAt < _freshTtl)
        {
            return new PersonReadResult(cached.Summary, cached.Exposures, IsStale: false, StaleAgeSeconds: 0);
        }

        try
        {
            var record = await GetRecordAsync(consumerPersonId, cancellationToken);
            if (record is null)
            {
                await cache.RemoveAsync(consumerPersonId, CancellationToken.None);
                return null;
            }

            var exposures = UpstreamMapper.MapExposures(record);
            var summary = UpstreamMapper.MapSummary(record, consumerPersonId, exposures);
            var data = new CachedPersonData(summary, exposures, timeProvider.GetUtcNow());
            await cache.SetAsync(consumerPersonId, data, cancellationToken);

            return new PersonReadResult(summary, exposures, IsStale: false, StaleAgeSeconds: 0);
        }
        catch (UpstreamUnavailableException exception) when (exception.Kind == UpstreamFailureKind.AccessDenied)
        {
            // A later outage must not resurrect a record the upstream has refused to serve.
            await cache.RemoveAsync(consumerPersonId, CancellationToken.None);
            throw;
        }
        catch (UpstreamUnavailableException exception) when (cached is not null &&
            exception.Kind is UpstreamFailureKind.Unavailable or UpstreamFailureKind.BadGateway)
        {
            var age = Math.Max(0, (int)(timeProvider.GetUtcNow() - cached.FetchedAt).TotalSeconds);
            return new PersonReadResult(cached.Summary, cached.Exposures, IsStale: true, age);
        }
    }

    public async Task<PagedResult<PersonSummary>> SearchAsync(
        string clientId,
        string query,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        // Stub limitation: the synthetic upstream returns the full match set, so sorting and
        // pagination happen here. Entitlement filtering stays in the store: only the
        // candidate consumer IDs are checked, in one query per batch. A production
        // implementation would also push paging into the data source and add a
        // stale-cache fallback for search.
        if (!await entitlements.HasAnyEntitlementAsync(clientId, cancellationToken))
        {
            return new PagedResult<PersonSummary>([], page, pageSize, 0);
        }

        var upstreamRecords = await upstream.SearchAsync(query, cancellationToken);
        if (upstreamRecords.Count == 0)
        {
            return new PagedResult<PersonSummary>([], page, pageSize, 0);
        }
        var upstreamIds = upstreamRecords
            .Select(record => record.RecordId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var consumerIds = await directory.GetConsumerIdsAsync(upstreamIds, cancellationToken);
        var candidateIds = consumerIds.Values.Distinct(StringComparer.Ordinal).ToArray();
        var entitledIds = await entitlements.GetEntitledConsumerIdsAsync(clientId, candidateIds, cancellationToken);
        var summaries = new List<PersonSummary>(upstreamRecords.Count);

        foreach (var record in upstreamRecords)
        {
            if (!consumerIds.TryGetValue(record.RecordId, out var consumerPersonId) ||
                !entitledIds.Contains(consumerPersonId))
            {
                continue;
            }

            summaries.Add(UpstreamMapper.MapSummary(record, consumerPersonId));
        }

        var total = summaries.Count;
        var ordered = summaries
            .OrderBy(summary => summary.FullName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(summary => summary.PersonId, StringComparer.Ordinal)
            .ToArray();

        // Compute the skip in long and saturate: page is caller-controlled and
        // (page - 1) * pageSize overflows int for absurd values, which would
        // otherwise wrap negative and silently return the first page.
        var skip = (long)(page - 1) * pageSize;
        var items = skip >= ordered.Length
            ? []
            : ordered.Skip((int)skip).Take(pageSize).ToArray();

        return new PagedResult<PersonSummary>(items, page, pageSize, total);
    }

    private async Task<UpstreamRecord?> GetRecordAsync(string consumerPersonId, CancellationToken cancellationToken)
    {
        var upstreamPersonId = await directory.GetUpstreamIdAsync(consumerPersonId, cancellationToken);
        return upstreamPersonId is null
            ? null
            : await upstream.GetRecordAsync(upstreamPersonId, cancellationToken);
    }
}
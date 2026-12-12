using Gateway.Core.Models;

namespace Gateway.Core.Upstream;

public static class UpstreamMapper
{
    public static PersonSummary MapSummary(UpstreamRecord record, string consumerPersonId) =>
        MapSummary(record, consumerPersonId, MapExposures(record));

    public static PersonSummary MapSummary(
        UpstreamRecord record,
        string consumerPersonId,
        IReadOnlyList<Exposure> exposures)
    {
        // RecordStatus is a closed upstream code (the synthetic upstream emits
        // 1 and 2). The gateway does not interpret its meaning, but an unknown
        // value is schema drift and fails the response with 502, consistent
        // with unknown exposure type/confidence codes.
        if (record.RecordStatus is not (1 or 2))
        {
            throw new UpstreamContractException(
                $"Upstream record '{record.RecordId}' contains unknown record status code {record.RecordStatus}.");
        }

        var dateOfBirth = UpstreamDate.Parse(record.DateOfBirth, "dateOfBirth");

        return new PersonSummary(
            consumerPersonId,
            FullName(record),
            dateOfBirth,
            exposures.Count,
            exposures.Count == 0 ? null : exposures.Max(exposure => exposure.EndDate));
    }

    public static IReadOnlyList<Exposure> MapExposures(UpstreamRecord record)
    {
        var mapped = new List<Exposure>();

        foreach (var period in record.ServicePeriods)
        {
            foreach (var exposure in period.Exposures)
            {
                // Fail the whole response (502 upstream_contract_violation) on an
                // unknown code rather than drop, coerce, or guess: dropping an
                // exposure would corrupt ExposureCount/LastExposureDate, and a
                // guessed type would mislead clients. This favours correctness
                // over availability — one bad upstream code makes that person
                // unavailable (and never serves stale data) until upstream is
                // fixed and this gateway learns the new code. Trade-off accepted.
                if (!Enum.IsDefined(typeof(ExposureType), exposure.TypeCode))
                {
                    throw new UpstreamContractException(
                        $"Upstream record '{record.RecordId}' contains unknown exposure type code {exposure.TypeCode}.");
                }

                if (!Enum.IsDefined(typeof(Confidence), exposure.ConfidenceCode))
                {
                    throw new UpstreamContractException(
                        $"Upstream record '{record.RecordId}' contains unknown confidence code {exposure.ConfidenceCode}.");
                }

                if (string.IsNullOrWhiteSpace(exposure.Location))
                {
                    throw new UpstreamContractException(
                        $"Upstream record '{record.RecordId}' contains an exposure without a location.");
                }

                var start = UpstreamDate.Parse(exposure.StartDate, "exposure.startDate");
                var end = UpstreamDate.Parse(exposure.EndDate, "exposure.endDate");
                if (end < start)
                {
                    throw new UpstreamContractException(
                        $"Upstream record '{record.RecordId}' contains an exposure that ends before it starts.");
                }

                mapped.Add(new Exposure(
                    (ExposureType)exposure.TypeCode,
                    exposure.Location.Trim(),
                    start,
                    end,
                    (Confidence)exposure.ConfidenceCode));
            }
        }

        return mapped;
    }

    private static string FullName(UpstreamRecord record)
    {
        var parts = new[] { record.FirstName, record.MiddleName, record.LastName }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim());

        return string.Join(' ', parts);
    }
}
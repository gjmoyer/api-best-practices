using System.Globalization;
using System.Text.Json;

namespace Gateway.Core.Upstream;

public static class UpstreamDate
{
    private static readonly string[] Formats = ["MM/dd/yyyy", "yyyy-MM-dd"];

    // DateTimeOffset.FromUnixTimeSeconds accepts only this range; an upstream epoch
    // outside it is schema drift and must surface as a contract violation (502),
    // not as an unhandled ArgumentOutOfRangeException (500).
    private const long MinEpochSeconds = -62135596800;
    private const long MaxEpochSeconds = 253402300799;

    public static DateOnly Parse(JsonElement value, string fieldName)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var epochSeconds))
        {
            if (epochSeconds is < MinEpochSeconds or > MaxEpochSeconds)
            {
                throw new UpstreamContractException(
                    $"Upstream field '{fieldName}' has an out-of-range epoch date value.");
            }

            return DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(epochSeconds).UtcDateTime);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                foreach (var format in Formats)
                {
                    if (DateOnly.TryParseExact(raw, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    {
                        return parsed;
                    }
                }
            }
        }

        throw new UpstreamContractException($"Upstream field '{fieldName}' has an unsupported date value.");
    }
}
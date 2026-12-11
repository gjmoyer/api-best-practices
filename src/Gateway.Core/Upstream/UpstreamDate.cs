using System.Globalization;
using System.Text.Json;

namespace Gateway.Core.Upstream;

public static class UpstreamDate
{
    private static readonly string[] Formats = ["MM/dd/yyyy", "yyyy-MM-dd"];

    public static DateOnly Parse(JsonElement value, string fieldName)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var epochSeconds))
        {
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
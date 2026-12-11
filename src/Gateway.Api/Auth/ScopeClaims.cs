using System.Security.Claims;

namespace Gateway.Api.Auth;

public static class ScopeClaims
{
    public const string RecordsRead = "records:read";
    public const string RecordsReadPolicy = "records:read";

    private static readonly string[] ScopeClaimTypes = ["gateway_scopes", "scope", "scp", "roles"];

    public static bool HasRecordsRead(ClaimsPrincipal principal) =>
        GetValues(principal).Any(value =>
            string.Equals(value, RecordsRead, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "Records.Read", StringComparison.OrdinalIgnoreCase));

    public static string? GetClientId(ClaimsPrincipal principal)
    {
        foreach (var claimType in new[] { "azp", "client_id", "appid" })
        {
            var value = principal.FindFirst(claimType)?.Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static IEnumerable<string> GetValues(ClaimsPrincipal principal) =>
        principal.Claims
            .Where(claim => ScopeClaimTypes.Contains(claim.Type, StringComparer.OrdinalIgnoreCase))
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
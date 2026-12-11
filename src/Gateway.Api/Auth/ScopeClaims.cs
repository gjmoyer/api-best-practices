using System.Security.Claims;

namespace Gateway.Api.Auth;

public static class ScopeClaims
{
    public const string RecordsRead = "records:read";
    public const string CorrectionsWrite = "corrections:write";
    public const string RecordsReadPolicy = "records:read";
    public const string CorrectionsWritePolicy = "corrections:write";

    private static readonly string[] ScopeClaimTypes = ["gateway_scopes", "scope", "scp", "roles"];

    public static bool HasRecordsRead(ClaimsPrincipal principal) =>
        HasScope(principal, RecordsRead, "Records.Read");

    public static bool HasCorrectionsWrite(ClaimsPrincipal principal) =>
        HasScope(principal, CorrectionsWrite, "Corrections.Write");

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

    private static bool HasScope(ClaimsPrincipal principal, params string[] acceptedValues) =>
        GetValues(principal).Any(value =>
            acceptedValues.Any(accepted => string.Equals(value, accepted, StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<string> GetValues(ClaimsPrincipal principal) =>
        principal.Claims
            .Where(claim => ScopeClaimTypes.Contains(claim.Type, StringComparer.OrdinalIgnoreCase))
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
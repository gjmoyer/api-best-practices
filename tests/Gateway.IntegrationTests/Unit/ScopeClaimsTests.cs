using System.Security.Claims;

using Gateway.Api.Auth;

namespace Gateway.IntegrationTests.Unit;

[TestClass]
public sealed class ScopeClaimsTests
{
    [TestMethod]
    public void HasRecordsRead_KeycloakGatewayScopesSpaceSeparated_ReturnsTrue()
    {
        var principal = Principal(("gateway_scopes", "records:read other-scope"));

        Assert.IsTrue(ScopeClaims.HasRecordsRead(principal));
        Assert.IsFalse(ScopeClaims.HasCorrectionsWrite(principal));
    }

    [TestMethod]
    public void HasScopes_ScopeClaimIsAccepted()
    {
        var principal = Principal(("scope", "corrections:write"));

        Assert.IsTrue(ScopeClaims.HasCorrectionsWrite(principal));
        Assert.IsFalse(ScopeClaims.HasRecordsRead(principal));
    }

    [TestMethod]
    public void HasCorrectionsWrite_EntraRoleIsAccepted()
    {
        var principal = Principal(("roles", "Corrections.Write"));

        Assert.IsTrue(ScopeClaims.HasCorrectionsWrite(principal));
        Assert.IsFalse(ScopeClaims.HasRecordsRead(principal));
    }

    [TestMethod]
    public void HasRecordsRead_EntraScpIsCaseInsensitive()
    {
        var principal = Principal(("scp", "RECORDS.READ"));

        Assert.IsTrue(ScopeClaims.HasRecordsRead(principal));
    }

    [TestMethod]
    public void HasScopes_NoScopeClaims_ReturnsFalse()
    {
        var principal = Principal(("sub", "client-1"));

        Assert.IsFalse(ScopeClaims.HasRecordsRead(principal));
        Assert.IsFalse(ScopeClaims.HasCorrectionsWrite(principal));
    }

    [TestMethod]
    public void HasRecordsRead_ScopeValueInUnrelatedClaimType_IsIgnored()
    {
        var principal = Principal(("department", "records:read"));

        Assert.IsFalse(ScopeClaims.HasRecordsRead(principal));
    }

    [TestMethod]
    public void GetClientId_PrefersAzpOverClientIdAndAppId()
    {
        var principal = Principal(
            ("appid", "app-id-value"),
            ("client_id", "client-id-value"),
            ("azp", "azp-value"));

        Assert.AreEqual("azp-value", ScopeClaims.GetClientId(principal));
    }

    [TestMethod]
    public void GetClientId_FallsBackToClientIdThenAppId()
    {
        Assert.AreEqual(
            "client-id-value",
            ScopeClaims.GetClientId(Principal(("client_id", "client-id-value"), ("appid", "app-id-value"))));
        Assert.AreEqual(
            "app-id-value",
            ScopeClaims.GetClientId(Principal(("appid", "app-id-value"))));
    }

    [TestMethod]
    public void GetClientId_SkipsWhitespaceValues()
    {
        var principal = Principal(("azp", " "), ("client_id", ""));

        Assert.IsNull(ScopeClaims.GetClientId(principal));
    }

    [TestMethod]
    public void GetClientId_NoClientClaims_ReturnsNull()
    {
        Assert.IsNull(ScopeClaims.GetClientId(Principal(("sub", "client-1"))));
    }

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(
            claims.Select(claim => new Claim(claim.Type, claim.Value)),
            "tests"));
}
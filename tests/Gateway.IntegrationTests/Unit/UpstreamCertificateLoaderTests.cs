using System.Security.Cryptography.X509Certificates;

using Gateway.IntegrationTests.Support;

using Upstream.Api.Models;

namespace Gateway.IntegrationTests.Unit;

[TestClass]
public sealed class UpstreamCertificateLoaderTests
{
    private static TestCertificates _certificates = null!;
    private static string _directory = string.Empty;
    private static string _serverCertPath = string.Empty;
    private static string _serverKeyPath = string.Empty;

    [ClassInitialize]
    public static void ClassInitialize(TestContext _)
    {
        _certificates = new TestCertificates();
        _directory = Path.Combine(Path.GetTempPath(), $"upstream-loader-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _serverCertPath = Path.Combine(_directory, "upstream.crt");
        _serverKeyPath = Path.Combine(_directory, "upstream.key");
        File.WriteAllText(_serverCertPath, _certificates.Server.ExportCertificatePem());
        File.WriteAllText(
            _serverKeyPath,
            _certificates.Server.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());
    }

    [ClassCleanup]
    public static void ClassCleanup()
    {
        _certificates.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [TestMethod]
    public void LoadFromPem_ValidServerFiles_ReturnsServerCertificate()
    {
        var certificate = UpstreamCertificateLoader.LoadFromPem(_serverCertPath, _serverKeyPath);

        Assert.AreEqual(_certificates.Server.Thumbprint, certificate.Thumbprint);
    }

    [TestMethod]
    public void LoadFromPem_MissingCertificate_ThrowsFileNotFound()
    {
        var missing = Path.Combine(_directory, "missing.crt");

        Assert.ThrowsExactly<FileNotFoundException>(
            () => UpstreamCertificateLoader.LoadFromPem(missing, _serverKeyPath));
    }

    [TestMethod]
    public void LoadFromPem_MissingKey_ThrowsFileNotFound()
    {
        var missing = Path.Combine(_directory, "missing.key");

        Assert.ThrowsExactly<FileNotFoundException>(
            () => UpstreamCertificateLoader.LoadFromPem(_serverCertPath, missing));
    }

    [TestMethod]
    public void LoadCertificate_ValidCa_ReturnsCaCertificate()
    {
        var certificate = UpstreamCertificateLoader.LoadCertificate(_certificates.CaCertPath);

        Assert.AreEqual(_certificates.Ca.Thumbprint, certificate.Thumbprint);
    }

    [TestMethod]
    public void LoadCertificate_MissingFile_ThrowsFileNotFound()
    {
        var missing = Path.Combine(_directory, "missing-ca.crt");

        Assert.ThrowsExactly<FileNotFoundException>(
            () => UpstreamCertificateLoader.LoadCertificate(missing));
    }

    [TestMethod]
    public void ValidateClientCertificate_PinnedGatewayClient_ReturnsTrue()
    {
        Assert.IsTrue(UpstreamCertificateLoader.ValidateClientCertificate(
            _certificates.Client, _certificates.Ca, "gateway", null));
    }

    [TestMethod]
    public void ValidateClientCertificate_MatchingThumbprint_ReturnsTrue()
    {
        Assert.IsTrue(UpstreamCertificateLoader.ValidateClientCertificate(
            _certificates.Client, _certificates.Ca, "gateway", _certificates.Client.Thumbprint));
    }

    [TestMethod]
    public void ValidateClientCertificate_ImpostorSubject_ReturnsFalse()
    {
        Assert.IsFalse(UpstreamCertificateLoader.ValidateClientCertificate(
            _certificates.ImpostorClient, _certificates.Ca, "gateway", null));
    }

    [TestMethod]
    public void ValidateClientCertificate_WrongThumbprint_ReturnsFalse()
    {
        Assert.IsFalse(UpstreamCertificateLoader.ValidateClientCertificate(
            _certificates.Client,
            _certificates.Ca,
            "gateway",
            _certificates.ImpostorClient.Thumbprint));
    }

    [TestMethod]
    public void ValidateClientCertificate_ServerCertificateAsClient_ReturnsFalse()
    {
        // EKU is serverAuth only, so the clientAuth chain policy rejects it.
        Assert.IsFalse(UpstreamCertificateLoader.ValidateClientCertificate(
            _certificates.Server, _certificates.Ca, "gateway", null));
    }

    [TestMethod]
    public void ValidateClientCertificate_NullCertificate_ReturnsFalse()
    {
        Assert.IsFalse(UpstreamCertificateLoader.ValidateClientCertificate(
            null, _certificates.Ca, "gateway", null));
    }
}
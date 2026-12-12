using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Gateway.Infrastructure.Upstream;

namespace Gateway.UnitTests;

[TestClass]
public sealed class PemCertificatesTests
{
    [TestMethod]
    public void LoadWithKey_MissingCertificate_ThrowsFileNotFound()
    {
        var directory = NewTempDirectory();
        try
        {
            var missingCert = Path.Combine(directory, "missing.crt");
            var missingKey = Path.Combine(directory, "missing.key");

            Assert.ThrowsExactly<FileNotFoundException>(
                () => PemCertificates.LoadWithKey(missingCert, missingKey));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void LoadWithKey_MissingKey_ThrowsFileNotFound()
    {
        var directory = NewTempDirectory();
        try
        {
            var certPath = Path.Combine(directory, "client.crt");
            File.WriteAllText(certPath, string.Empty);

            Assert.ThrowsExactly<FileNotFoundException>(
                () => PemCertificates.LoadWithKey(certPath, Path.Combine(directory, "missing.key")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void Load_MissingCaFile_ThrowsFileNotFound()
    {
        var directory = NewTempDirectory();
        try
        {
            Assert.ThrowsExactly<FileNotFoundException>(
                () => PemCertificates.Load(Path.Combine(directory, "missing-ca.crt")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void ValidateServerCertificate_NullCertificate_ReturnsFalse()
    {
        using var ca = CreateCa("CN=Test CA");

        Assert.IsFalse(PemCertificates.ValidateServerCertificate(
            null, ca, System.Net.Security.SslPolicyErrors.None));
    }

    [TestMethod]
    public void ValidateServerCertificate_NameMismatch_ReturnsFalse()
    {
        using var ca = CreateCa("CN=Test CA");

        Assert.IsFalse(PemCertificates.ValidateServerCertificate(
            ca,
            ca,
            System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    [TestMethod]
    public void ValidateServerCertificate_ValidServerCertificate_ReturnsTrue()
    {
        using var ca = CreateCa("CN=Test CA");
        using var server = CreateServerLeaf(ca);

        Assert.IsTrue(PemCertificates.ValidateServerCertificate(
            server, ca, System.Net.Security.SslPolicyErrors.None));
    }

    [TestMethod]
    public void ValidateServerCertificate_UntrustedIssuer_ReturnsFalse()
    {
        using var ca = CreateCa("CN=Trusted CA");
        using var otherCa = CreateCa("CN=Other CA");

        Assert.IsFalse(PemCertificates.ValidateServerCertificate(
            otherCa, ca, System.Net.Security.SslPolicyErrors.None));
    }

    private static string NewTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"pem-cert-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static X509Certificate2 CreateCa(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private static X509Certificate2 CreateServerLeaf(X509Certificate2 issuer)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());

        // Cap the leaf at the issuer expiry: certificate times are truncated
        // to seconds, so an independent UtcNow here can land one second past
        // the issuer's NotAfter and Create throws.
        var requestedExpiry = DateTimeOffset.UtcNow.AddYears(1);
        var issuerExpiry = new DateTimeOffset(issuer.NotAfter);
        var leafExpiry = requestedExpiry <= issuerExpiry ? requestedExpiry : issuerExpiry;

        using var certificate = request.Create(
            issuer,
            DateTimeOffset.UtcNow.AddDays(-1),
            leafExpiry,
            RandomNumberGenerator.GetBytes(16));
        using var withKey = certificate.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(
            withKey.Export(X509ContentType.Pfx),
            password: null,
            X509KeyStorageFlags.Exportable);
    }
}
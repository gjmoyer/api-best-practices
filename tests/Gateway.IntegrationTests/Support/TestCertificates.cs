using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Gateway.IntegrationTests.Support;

public sealed class TestCertificates : IDisposable
{
    private readonly string _directory;

    public X509Certificate2 Ca { get; }
    public X509Certificate2 Server { get; }
    public X509Certificate2 Client { get; }
    public X509Certificate2 ImpostorClient { get; }
    public string CaCertPath { get; }
    public string ClientCertPath { get; }
    public string ClientKeyPath { get; }

    public TestCertificates()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"gateway-test-certs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        CaCertPath = Path.Combine(_directory, "ca.crt");
        ClientCertPath = Path.Combine(_directory, "gateway.crt");
        ClientKeyPath = Path.Combine(_directory, "gateway.key");

        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Gateway Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));

        Ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
        Server = CreateLeaf("CN=localhost", Ca, serverCertificate: true);
        Client = CreateLeaf("CN=gateway", Ca, serverCertificate: false);
        ImpostorClient = CreateLeaf("CN=impostor", Ca, serverCertificate: false);

        File.WriteAllText(CaCertPath, Ca.ExportCertificatePem());
        File.WriteAllText(ClientCertPath, Client.ExportCertificatePem());
        File.WriteAllText(ClientKeyPath, Client.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());
    }

    public HttpClient CreateDirectClient(bool includeClientCertificate) =>
        CreateDirectClient(includeClientCertificate ? Client : null);

    public HttpClient CreateDirectClient(X509Certificate2? clientCertificate)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                ValidateServer(certificate, Ca, errors)
        };

        if (clientCertificate is not null)
        {
            handler.ClientCertificates.Add(clientCertificate);
        }

        return new HttpClient(handler);
    }

    public static bool ValidateClient(
        X509Certificate2? certificate,
        X509Certificate2 ca,
        string allowedSubject = "gateway",
        string? allowedThumbprint = null)
    {
        if (certificate is null)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        if (!chain.Build(certificate))
        {
            return false;
        }

        var simpleName = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        if (!string.Equals(simpleName, allowedSubject, StringComparison.Ordinal))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(allowedThumbprint) ||
               string.Equals(certificate.Thumbprint, allowedThumbprint, StringComparison.OrdinalIgnoreCase);
    }

    public static bool ValidateServer(X509Certificate? certificate, X509Certificate2 ca, SslPolicyErrors errors)
    {
        if (certificate is null || (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        return chain.Build(certificate as X509Certificate2 ?? new X509Certificate2(certificate));
    }

    public void Dispose()
    {
        Ca.Dispose();
        Server.Dispose();
        Client.Dispose();
        ImpostorClient.Dispose();

        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static X509Certificate2 CreateLeaf(string subject, X509Certificate2 issuer, bool serverCertificate)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection
            {
                new(serverCertificate ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")
            },
            false));

        if (serverCertificate)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
        }

        // Cap the leaf at the issuer expiry, as in PemCertificatesTests: an
        // independent UtcNow can otherwise land past the issuer's NotAfter.
        var requestedExpiry = DateTimeOffset.UtcNow.AddYears(1);
        var issuerExpiry = new DateTimeOffset(issuer.NotAfter);
        var leafExpiry = requestedExpiry <= issuerExpiry ? requestedExpiry : issuerExpiry;

        var serial = RandomNumberGenerator.GetBytes(16);
        using var certificate = request.Create(
            issuer,
            DateTimeOffset.UtcNow.AddDays(-1),
            leafExpiry,
            serial);
        using var withKey = certificate.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(
            withKey.Export(X509ContentType.Pfx),
            password: null,
            X509KeyStorageFlags.Exportable);
    }
}
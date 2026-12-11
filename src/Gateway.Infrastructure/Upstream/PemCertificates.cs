using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Gateway.Infrastructure.Upstream;

internal static class PemCertificates
{
    public static X509Certificate2 LoadWithKey(string certificatePath, string keyPath)
    {
        if (!File.Exists(certificatePath) || !File.Exists(keyPath))
        {
            throw new FileNotFoundException(
                $"Client certificate or key not found. Expected '{certificatePath}' and '{keyPath}'. Run scripts/gen-certs.sh.");
        }

        using var certificate = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null);
    }

    public static X509Certificate2 Load(string certificatePath)
    {
        if (!File.Exists(certificatePath))
        {
            throw new FileNotFoundException(
                $"CA certificate not found. Expected '{certificatePath}'. Run scripts/gen-certs.sh.");
        }

        return X509Certificate2.CreateFromPem(File.ReadAllText(certificatePath));
    }

    public static bool ValidateServerCertificate(
        X509Certificate? certificate,
        X509Certificate2 caCertificate,
        System.Net.Security.SslPolicyErrors errors)
    {
        if (certificate is null ||
            (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(caCertificate);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));

        return chain.Build(certificate as X509Certificate2 ?? new X509Certificate2(certificate));
    }
}
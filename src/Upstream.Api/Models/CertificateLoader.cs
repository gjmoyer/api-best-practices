using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Upstream.Api.Models;

public static class UpstreamCertificateLoader
{
    public static X509Certificate2 LoadFromPem(string certificatePath, string keyPath)
    {
        if (!File.Exists(certificatePath))
        {
            throw new FileNotFoundException(
                $"Certificate not found at '{certificatePath}'. Run scripts/gen-certs.sh before starting the upstream.",
                certificatePath);
        }

        if (!File.Exists(keyPath))
        {
            throw new FileNotFoundException(
                $"Certificate key not found at '{keyPath}'. Run scripts/gen-certs.sh before starting the upstream.",
                keyPath);
        }

        using var certificate = X509Certificate2.CreateFromPemFile(certificatePath, keyPath);
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null);
    }

    public static X509Certificate2 LoadCertificate(string certificatePath)
    {
        if (!File.Exists(certificatePath))
        {
            throw new FileNotFoundException(
                $"Certificate not found at '{certificatePath}'. Run scripts/gen-certs.sh before starting the upstream.",
                certificatePath);
        }

        return X509Certificate2.CreateFromPem(File.ReadAllText(certificatePath));
    }

    public static bool ValidateClientCertificate(
        X509Certificate2? certificate,
        X509Certificate2 caCertificate,
        string allowedSubject,
        string? allowedThumbprint)
    {
        if (certificate is null)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(caCertificate);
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

        if (!string.IsNullOrWhiteSpace(allowedThumbprint) &&
            !string.Equals(certificate.Thumbprint, allowedThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}
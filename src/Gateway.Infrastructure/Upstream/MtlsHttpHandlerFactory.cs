using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

using Gateway.Infrastructure.Options;

namespace Gateway.Infrastructure.Upstream;

internal static class MtlsHttpHandlerFactory
{
    public static SocketsHttpHandler Create(UpstreamOptions options)
    {
        var clientCertificate = PemCertificates.LoadWithKey(
            options.ClientCertificatePath,
            options.ClientKeyPath);
        var caCertificate = PemCertificates.Load(options.CaCertificatePath);

        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };

        handler.SslOptions.ClientCertificates = new X509CertificateCollection { clientCertificate };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            PemCertificates.ValidateServerCertificate(certificate, caCertificate, errors);

        return handler;
    }
}
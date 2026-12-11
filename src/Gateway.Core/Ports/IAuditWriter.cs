using Gateway.Core.Audit;

namespace Gateway.Core.Ports;

public interface IAuditWriter
{
    Task WriteAsync(IReadOnlyList<AuditEntry> entries, CancellationToken cancellationToken);
}
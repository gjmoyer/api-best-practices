namespace Gateway.Core.Audit;

public sealed class AuditUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
using Gateway.Core.Ports;

namespace Gateway.Api.Middleware;

public sealed class CorrelationContext : ICorrelationContext
{
    private static readonly AsyncLocal<string?> CurrentValue = new();

    public string? Current => CurrentValue.Value;

    public IDisposable Begin(string correlationId)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = correlationId;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}
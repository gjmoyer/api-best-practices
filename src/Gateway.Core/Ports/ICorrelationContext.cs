namespace Gateway.Core.Ports;

public interface ICorrelationContext
{
    string? Current { get; }
}
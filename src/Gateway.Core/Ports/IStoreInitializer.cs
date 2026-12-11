namespace Gateway.Core.Ports;

public interface IStoreInitializer
{
    Task InitializeAsync(CancellationToken cancellationToken);
}

public interface IStoreHealthCheck
{
    Task<bool> IsHealthyAsync(CancellationToken cancellationToken);
}
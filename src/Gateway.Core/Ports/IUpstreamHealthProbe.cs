namespace Gateway.Core.Ports;

public interface IUpstreamHealthProbe
{
    Task<bool> IsHealthyAsync(CancellationToken cancellationToken);
}
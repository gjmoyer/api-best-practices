using Gateway.Core.Corrections;

namespace Gateway.Core.Ports;

public interface ICorrectionWriter
{
    Task<CorrectionCreationResult> CreateAsync(
        CorrectionSubmission submission,
        CancellationToken cancellationToken);
}
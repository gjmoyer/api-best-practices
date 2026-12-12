namespace Upstream.Api;

// Entry-point marker so tests can host this app with WebApplicationFactory<UpstreamMarker>
// without referencing the generated top-level Program type (which collides with Gateway.Api's).
public sealed class UpstreamMarker;
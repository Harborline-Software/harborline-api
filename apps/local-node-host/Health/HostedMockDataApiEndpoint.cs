using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Harborline.Api.LocalNodeHost.MockData;

namespace Harborline.Api.LocalNodeHost.Health;

/// <summary>
/// T-1311 — maps <see cref="MockDataRoutes"/> onto the shared listener. Added only when the node runs with
/// <c>LocalNode:MockData:Enabled</c> (Development only), which also keeps the pack navigation route unmapped.
/// </summary>
public sealed class HostedMockDataApiEndpoint(
    SharedHostedWebApp sharedApp,
    LocalNodeMockData data,
    ILogger<HostedMockDataApiEndpoint> logger) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        sharedApp.MapApiRoutes(app => MockDataRoutes.Map(app, data));
        logger.LogWarning(
            "Mock data is ON (LocalNode:MockData:Enabled): serving the v7 mock pages, records, account and navigation.");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

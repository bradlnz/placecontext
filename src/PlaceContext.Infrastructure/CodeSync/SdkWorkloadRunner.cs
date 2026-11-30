using Microsoft.Extensions.DependencyInjection;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Workload;

namespace PlaceContext.Infrastructure.CodeSync;
public sealed class SdkWorkloadRunner(IServiceScopeFactory scopes, IWorkloadRunner platform, IWorkloadOutputBuffer output) : IWorkloadRunner
{
    public async Task<WorkloadRunResult> RunAsync(WorkloadRunRequest request, CancellationToken ct = default)
    {
        if (request.SdkPackage is null)
        {
            return await platform.RunAsync(request, ct);
        }

        if (request.Network is not null || request.ArtifactMounts.Count != 0)
        {
            throw new ArgumentException("SDK functions use their application's own environment; worker networks and reduce mounts do not apply.");
        }

        Guid id;
        await using (var scope = scopes.CreateAsyncScope())
        {
            id = await scope.ServiceProvider.GetRequiredService<ISdkWorkQueue>().EnqueueAsync(request, ct);
        }

        output.Set(request.CorrelationId, $"Waiting for SDK '{request.SdkPackage}' to execute '{request.SdkFunction}' in its application process.");
        try
        {
            while (true)
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISdkWorkQueue>().ResultAsync(id, ct);
                if (result is not null)
                {
                    output.Set(request.CorrelationId, result.Stdout + result.Stderr);
                    return result;
                }

                await Task.Delay(500, ct);
            }
        }
        finally
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISdkWorkQueue>().CancelAsync(request.CorrelationId, CancellationToken.None);
            output.Complete(request.CorrelationId);
        }
    }

    public async Task CancelAsync(string correlationId, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await scope.ServiceProvider.GetRequiredService<ISdkWorkQueue>().CancelAsync(correlationId, ct))
        {
            await platform.CancelAsync(correlationId, ct);
        }
    }
}

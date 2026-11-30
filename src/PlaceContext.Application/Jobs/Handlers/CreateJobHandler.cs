using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Dtos;
using PlaceContext.Application.Shared;
using PlaceContext.Domain.Entities;
using PlaceContext.Domain.Repositories;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

public sealed class CreateJobHandler : ICommandHandler<CreateJobCommand, JobView>
{
    private readonly IJobRepository _jobs;
    private readonly IUnitOfWork _uow;
    private readonly IClock _clock;

    public CreateJobHandler(IJobRepository jobs, IUnitOfWork uow, IClock clock)
    {
        _jobs = jobs;
        _uow = uow;
        _clock = clock;
    }

    public async Task<JobView> HandleAsync(CreateJobCommand command, CancellationToken ct = default)
    {
        var mapSource = WorkloadSourceResolver.ResolveRequired(
            command.MapImage, command.MapRuntimeId, command.MapSource, command.MapEntrypoint, command.MapFiles,
            parameterContext: "Map", sdkPackage: command.SdkPackage, sdkFunction: command.SdkFunction);

        var mapSpec = new MapSpec(mapSource, command.InputPayloads, command.MapEnv);

        ReduceSpec? reduceSpec = null;
        var reduceSource = WorkloadSourceResolver.Resolve(
            command.ReduceImage, command.ReduceRuntimeId, command.ReduceSource, command.ReduceEntrypoint, command.ReduceFiles,
            parameterContext: "Reduce");
        if (reduceSource is not null)
        {
            reduceSpec = new ReduceSpec(reduceSource, command.ReduceEnv ?? new Dictionary<string, string>());
        }
        var policy = new ExitCodePolicy(command.SuccessExitCodes, command.PartialExitCodes);

        var job = Job.Create(
            command.ProjectId,
            command.Name,
            command.Description,
            mapSpec,
            reduceSpec,
            command.ConcurrencyLimit,
            policy,
            _clock.UtcNow,
            allowNetworkEgress: command.AllowNetworkEgress,
            allowApiInvocation: command.AllowApiInvocation,
            parameters: JobParameterMapper.ToDomain(command.Parameters),
            postJobActions: command.PostJobActions,
            returnType: command.ReturnType,
            returnFileName: command.ReturnFileName,
            retryCount: command.RetryCount,
            retryDelaySeconds: command.RetryDelaySeconds,
            mcpConnectionIds: command.McpConnectionIds);

        await _jobs.AddAsync(job, ct);
        await _uow.SaveChangesAsync(ct);

        return JobViewMapper.ToView(job);
    }
}

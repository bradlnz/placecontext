using System.Text.Json;
using System.Text.RegularExpressions;
using PlaceContext.Application.Dtos;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.CodeSync;
public static class CodeManifestMapping
{
    public static void Validate(CodeManifest manifest)
    {
        if (manifest is null || manifest.Version != 1)
        {
            throw new ArgumentException("A version 1 code manifest is required.");
        }

        ValidateKey(manifest.Package);
        if (manifest.Jobs is null || manifest.Workflows is null || manifest.Jobs.Count > 200 || manifest.Workflows.Count > 100)
        {
            throw new ArgumentException("A manifest supports up to 200 jobs and 100 workflows.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var job in manifest.Jobs)
        {
            if (job is null)
            {
                throw new ArgumentException("Job definitions cannot be null.");
            }

            ValidateKey(job.Key);
            ValidateName(job.Name);
            if (!keys.Add(job.Key))
            {
                throw new ArgumentException($"Duplicate job key '{job.Key}'.");
            }

            if (job.Parameters is null || job.Parameters.Count > 64 || job.Parameters.Any(parameter => parameter is null) || job.Parameters.Select(parameter => parameter.Name).Distinct(StringComparer.Ordinal).Count() != job.Parameters.Count || job.Defaults.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException($"Job '{job.Key}' needs unique input parameters and an object of defaults.");
            }
        }

        var workflows = new HashSet<string>(StringComparer.Ordinal);
        var ids = keys.ToDictionary(key => key, _ => Guid.NewGuid(), StringComparer.Ordinal);
        foreach (var workflow in manifest.Workflows)
        {
            if (workflow is null)
            {
                throw new ArgumentException("Workflow definitions cannot be null.");
            }

            ValidateKey(workflow.Key);
            ValidateName(workflow.Name);
            if (!workflows.Add(workflow.Key) || workflow.Steps is null || workflow.Steps.Count is < 1 or > 200)
            {
                throw new ArgumentException("Workflow keys must be unique and each workflow needs 1–200 steps.");
            }

            foreach (var step in workflow.Steps)
            {
                ToStage(step, ids);
            }
        }
    }

    private static void ValidateKey(string key)
    {
        if (key is null || key.Length > 120 || !Regex.IsMatch(key, @"\A[a-zA-Z][a-zA-Z0-9_.-]*\z"))
        {
            throw new ArgumentException("Code keys must start with a letter and contain letters, digits, dots, underscores or hyphens (up to 120 characters).");
        }
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
        {
            throw new ArgumentException("Names are required and may contain up to 200 characters.");
        }
    }

    public static JobRequest ToJobRequest(CodeManifest manifest, CodeJobDefinition job) => new(Name: job.Name, Description: job.Description, MapImage: null, MapRuntimeId: null, MapSource: null, MapEntrypoint: null, MapFiles: null, InputPayloads: [job.Defaults.GetRawText()], MapEnv: new Dictionary<string, string>(), SdkPackage: manifest.Package, SdkFunction: job.Key, ReduceImage: null, ReduceRuntimeId: null, ReduceSource: null, ReduceEntrypoint: null, ReduceFiles: null, ReduceEnv: null, RetryCount: job.RetryCount, RetryDelaySeconds: job.RetryDelaySeconds, Parameters: job.Parameters.Select(parameter => new JobParameterRequest(parameter.Name, parameter.Label, parameter.Required, parameter.Type, parameter.Options)).ToArray());
    public static ChainStage ToStage(CodeWorkflowStep step, IReadOnlyDictionary<string, Guid> jobs)
    {
        if (step is null)
        {
            throw new ArgumentException("Workflow steps cannot be null.");
        }

        var gate = step.When is null ? null : new ConditionGate(step.When);
        if (step.Type == "job")
        {
            if (step.Job is null || !jobs.TryGetValue(step.Job, out var id))
            {
                throw new ArgumentException($"Unknown job key '{step.Job}'.");
            }

            return new ChainStage([id], gate);
        }

        if (step.Type is not (LoopChainAction.HumanType or LoopChainAction.AgentType or LoopChainAction.TaskType))
        {
            throw new ArgumentException($"Unknown SDK step type '{step.Type}'.");
        }

        return new ChainStage([], gate, action: new LoopChainAction(step.Type, step.Instructions!, step.ResponseField!, step.ResponseType, step.Type == LoopChainAction.HumanType ? LoopChainAction.ExternalAgent : step.AgentProvider, step.ConnectionId, step.Model, step.AgentId));
    }
}

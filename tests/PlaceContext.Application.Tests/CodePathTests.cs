using System.Text.Json;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Features;
using PlaceContext.Application.Jobs;

namespace PlaceContext.Application.Tests;
public sealed class CodePathTests
{
    [Theory]
    [InlineData("jobs/prepare", "job")]
    [InlineData("workflows/order", "workflow")]
    public async Task Path_resolves_within_package_and_returns_durable_receipt(string path, string kind)
    {
        var state = new State();
        var handler = new InvokeCodePathHandler(state, state, state);
        var run = await handler.HandleAsync(new(state.Project, "orders", path, JsonSerializer.Deserialize<JsonElement>("{\"customer\":\"Ada\"}")));
        Assert.Equal((state.Project, "orders", kind, path.Split('/')[1]), state.Resolved);
        Assert.Equal(state.Definition, run.DefinitionId);
        Assert.Equal(state.RunId, run.RunId);
        Assert.Equal(state.Tracking, run.TrackingId);
        Assert.Contains("Ada", state.Input);
    }

    [Theory]
    [InlineData("../jobs/prepare", "{}")]
    [InlineData("jobs/", "{}")]
    [InlineData("other/prepare", "{}")]
    [InlineData("jobs/prepare", "[]")]
    public async Task Rejects_invalid_paths_and_input(string path, string input)
    {
        var state = new State();
        await Assert.ThrowsAsync<ArgumentException>(() => new InvokeCodePathHandler(state, state, state).HandleAsync(new(state.Project, "orders", path, JsonSerializer.Deserialize<JsonElement>(input))));
        Assert.Null(state.Input);
    }

    [Theory]
    [InlineData("job", "Queued")]
    [InlineData("job", "Running")]
    [InlineData("workflow", "Queued")]
    [InlineData("workflow", "AwaitingInput")]
    public async Task Cancellation_revokes_receipt_before_stopping_run(string kind, string status)
    {
        var state = new State
        {
            Status = status
        };
        var run = new CodeRunReference(kind, state.Definition, state.RunId, state.Tracking, status);
        var result = await new CodeRunHandler(state, state, state, state).HandleAsync(new(state.Project, "cancel", run));
        Assert.Equal("Cancelled", result.Status);
        Assert.Equal(new[] { "access", "receipt", "run" }, state.Events);
    }

    [Fact]
    public async Task Cannot_cancel_a_forged_receipt_or_a_completed_run()
    {
        var state = new State();
        var handler = new CodeRunHandler(state, state, state, state);
        var run = new CodeRunReference("workflow", state.Definition, Guid.NewGuid(), state.Tracking, "Queued");
        await Assert.ThrowsAsync<KeyNotFoundException>(() => handler.HandleAsync(new(state.Project, "cancel", run)));
        Assert.DoesNotContain("receipt", state.Events);
        state.Status = "Succeeded";
        Assert.Equal("Succeeded", (await handler.HandleAsync(new(state.Project, "cancel", run with { RunId = state.RunId }))).Status);
        Assert.DoesNotContain("run", state.Events);
    }

    private sealed class State : ICodeSyncStore, IJobRunSubmissionQueue, IJobChainSubmissionQueue, IDispatcher
    {
        public Guid Project = Guid.NewGuid(), Definition = Guid.NewGuid(), RunId = Guid.NewGuid(), Tracking = Guid.NewGuid();
        public string Status = "Queued";
        public string? Input;
        public (Guid, string, string, string) Resolved;
        public List<string> Events = [];
        public Task EnsureProjectAccessAsync(Guid projectId, CancellationToken ct)
        {
            Assert.Equal(Project, projectId);
            Events.Add("access");
            return Task.CompletedTask;
        }

        public Task<Guid> ResolveAsync(Guid projectId, string package, string kind, string key, CancellationToken ct)
        {
            Resolved = (projectId, package, kind, key);
            return Task.FromResult(Definition);
        }

        public Task CancelSubmissionAsync(Guid projectId, string kind, Guid trackingId, CancellationToken ct)
        {
            Events.Add("receipt");
            return Task.CompletedTask;
        }

        public Task<CodeSyncResult> ApplyAsync(Guid projectId, CodeManifest manifest, bool overwrite, CancellationToken ct) => throw new NotSupportedException();
        private JobRunSubmission Job() => new(Tracking, Project, Definition, RunId, Status, 0, null, DateTimeOffset.UtcNow, null, null);
        private JobChainSubmission Workflow() => new(Tracking, Project, Definition, RunId, Status, 0, null, DateTimeOffset.UtcNow, null, null);
        public Task<JobRunSubmission> EnqueueAsync(Guid projectId, Guid jobId, string? inputPayload, Guid? runId = null, CancellationToken ct = default)
        {
            Input = inputPayload;
            return Task.FromResult(Job());
        }

        public Task<JobRunSubmission?> GetAsync(Guid projectId, Guid jobId, Guid trackingId, CancellationToken ct = default) => Task.FromResult<JobRunSubmission?>(Job());
        public Task<JobChainSubmission> EnqueueAsync(Guid projectId, Guid chainId, string? inputPayload, string? idempotencyKey = null, CancellationToken ct = default, Guid? queueId = null, int? messageTtlSeconds = null, int receiptRetentionDays = 30, int maxAttempts = 3, int retryDelaySeconds = 3, DateTimeOffset? availableAt = null, IReadOnlyDictionary<int, string>? stepPayloadOverrides = null, Guid? replayOriginalRunId = null, int? replayFromStepIndex = null)
        {
            Input = inputPayload;
            return Task.FromResult(Workflow());
        }

        public Task<string> ResumeAsync(Guid chainRunId, Guid inputRequestId, string valuesJson, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<JobChainSubmission?> GetAsync(Guid trackingId, CancellationToken ct = default) => Task.FromResult<JobChainSubmission?>(Workflow());
        public Task<T> Query<T>(IQuery<T> query, CancellationToken ct = default) => Task.FromResult(default(T)!);
        public Task<T> Send<T>(ICommand<T> command, CancellationToken ct = default)
        {
            Assert.Contains("receipt", Events);
            Assert.True(command is CancelJobRunCommand or CancelChainRunCommand);
            Events.Add("run");
            return Task.FromResult((T)(object)true);
        }
    }
}

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.Auth;
using PlaceContext.Application.Tenancy;
using PlaceContext.Application.Secrets;
using PlaceContext.Application.Workload;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Infrastructure.CodeSync;
public sealed class EfSdkWorkQueue(AppDbContext db, IDataEncryptor encryption,
	ICurrentUser? currentUser = null, IPermissionService? permissions = null, ISdkDataQueryPolicy? dataPolicy = null) : ISdkWorkQueue
{
    private const string Purpose = "sdk.invocation.v1";
    public async Task<Guid> EnqueueAsync(WorkloadRunRequest request, CancellationToken ct)
    {
        var project = request.ProjectId ?? throw new ArgumentException("SDK calls require a project.");
        await db.EnsureProjectAccessAsync(project, ct);
        if (!await db.CodePackages.AnyAsync(p => p.ProjectId == project && p.Name == request.SdkPackage, ct))
        {
            throw new ArgumentException("Sync this SDK package before executing functions.");
        }

		// Polling uses a management service principal. Only an entitled, real initiating member may authorize data reads.
		Guid? readerId = null;
		if (currentUser is { IsAuthenticated: true } && currentUser.UserId != Guid.Empty
			&& currentUser.UserId != TrustedServicePrincipals.ManagementApiUserId && permissions is not null
			&& dataPolicy?.HasGrant(project, request.SdkPackage!, request.SdkFunction!) == true)
		{
			var effective = await permissions.GetEffectivePermissionsAsync(ct);
			if (effective.Contains(Permission.JobsRun) && effective.Contains(Permission.DataRead)
				&& await db.Users.AnyAsync(user => user.Id == currentUser.UserId
					&& user.Email != TrustedServicePrincipals.LocalOperatorEmail, ct))
			{
				readerId = currentUser.UserId;
			}
		}
        var row = new SdkInvocationRow
        {
            Id = Guid.NewGuid(),
            ProjectId = project,
            Package = request.SdkPackage!,
            Function = request.SdkFunction!,
			DataReaderUserId = readerId,
            CorrelationId = request.CorrelationId,
            Input = encryption.Protect(request.StdinPayload, Purpose),
            CreatedAt = DateTimeOffset.UtcNow,
            Deadline = DateTimeOffset.UtcNow.AddSeconds(request.TimeoutSeconds ?? 1800)
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return row.Id;
    }

    public async Task<WorkloadRunResult?> ResultAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Set<SdkInvocationRow>().AsNoTracking().SingleAsync(x => x.Id == id, ct);
        if (row.Status == "Succeeded")
        {
            var output = encryption.Unprotect(row.Output!, Purpose);
            return new(0, output, output, "");
        }

        if (row.Status == "Failed")
        {
            return new(1, null, "", encryption.Unprotect(row.Error!, Purpose));
        }

        if (row.Status == "Cancelled")
        {
            throw new OperationCanceledException("SDK execution was cancelled.");
        }

        if (row.Deadline <= DateTimeOffset.UtcNow || (row.Status == "Running" && row.LeaseExpiresAt <= DateTimeOffset.UtcNow))
        {
            await CancelAsync(row.CorrelationId, ct);
            return new(1, null, "", "SDK worker disconnected or execution timed out. Check that the SDK worker is running. The invocation was not redelivered.");
        }

        return null;
    }

    public async Task<bool> CancelAsync(string correlationId, CancellationToken ct)
    {
        await db.Set<SdkInvocationRow>().Where(x => x.CorrelationId == correlationId && (x.Status == "Pending" || x.Status == "Running")).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Cancelled"), ct);
        return await db.Set<SdkInvocationRow>().AnyAsync(x => x.CorrelationId == correlationId, ct);
    }

    public async Task<SdkInvocation?> ClaimAsync(Guid projectId, string package, CancellationToken ct)
    {
        await db.EnsureProjectAccessAsync(projectId, ct);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var now = DateTimeOffset.UtcNow;
            var row = await db.Set<SdkInvocationRow>().AsNoTracking().Where(x => x.ProjectId == projectId && x.Package == package && x.Status == "Pending" && x.Deadline > now).OrderBy(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            if (row is null)
            {
                return null;
            }

            var lease = Guid.NewGuid();
            var changed = await db.Set<SdkInvocationRow>().Where(x => x.Id == row.Id && x.Status == "Pending" && x.Deadline > now).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "Running").SetProperty(x => x.Lease, lease).SetProperty(x => x.LeaseExpiresAt, now.AddSeconds(45)), ct);
            if (changed == 1)
            {
                return new(row.Id, lease, row.Function, JsonSerializer.Deserialize<JsonElement>(encryption.Unprotect(row.Input, Purpose)), row.Deadline);
            }
        }

        return null;
    }

    public async Task<bool> HeartbeatAsync(Guid projectId, Guid id, Guid lease, CancellationToken ct)
    {
        await db.EnsureProjectAccessAsync(projectId, ct);
        var now = DateTimeOffset.UtcNow;
        return await db.Set<SdkInvocationRow>().Where(x => x.Id == id && x.ProjectId == projectId && x.Lease == lease && x.Status == "Running" && x.Deadline > now && x.LeaseExpiresAt > now).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseExpiresAt, now.AddSeconds(45)), ct) == 1;
    }

    public async Task<bool> CompleteAsync(Guid projectId, Guid id, Guid lease, JsonElement output, string? error, CancellationToken ct)
    {
        await db.EnsureProjectAccessAsync(projectId, ct);
        var now = DateTimeOffset.UtcNow;
        var json = error is null ? encryption.Protect(output.GetRawText(), Purpose) : null;
        var failure = error is null ? null : encryption.Protect(error, Purpose);
        var updated = await db.Set<SdkInvocationRow>().Where(x => x.Id == id && x.ProjectId == projectId && x.Lease == lease && x.Status == "Running" && x.Deadline > now && x.LeaseExpiresAt > now).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, error == null ? "Succeeded" : "Failed").SetProperty(x => x.Output, json).SetProperty(x => x.Error, failure), ct);
        if (updated == 1)
        {
            return true;
        }

        // Retried delivery acknowledgements are safe, but must match the original result.
        var prior = await db.Set<SdkInvocationRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProjectId == projectId && x.Lease == lease, ct);
        return prior is not null && (error is null ? prior.Status == "Succeeded" && encryption.Unprotect(prior.Output!, Purpose) == output.GetRawText() : prior.Status == "Failed" && encryption.Unprotect(prior.Error!, Purpose) == error);
    }
}

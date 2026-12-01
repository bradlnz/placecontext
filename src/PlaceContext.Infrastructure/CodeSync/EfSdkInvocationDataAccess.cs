using Microsoft.EntityFrameworkCore;
using PlaceContext.Application.Access;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Auth;
using PlaceContext.Infrastructure.Persistence;

namespace PlaceContext.Infrastructure.CodeSync;

public sealed class EfSdkInvocationDataAccess(AppDbContext db, IPermissionService permissions) : ISdkInvocationDataAccess
{
	public async Task<SdkDataInvocation?> FindAuthorizedAsync(Guid projectId, Guid invocationId, Guid lease, CancellationToken ct)
	{
		await db.EnsureProjectAccessAsync(projectId, ct);
		var now = DateTimeOffset.UtcNow;
		var invocation = await db.Set<SdkInvocationRow>().AsNoTracking()
			.Where(row => row.ProjectId == projectId && row.Id == invocationId && row.Lease == lease
				&& row.Status == "Running" && row.LeaseExpiresAt > now && row.Deadline > now && row.DataReaderUserId != null)
			.Select(row => new SdkDataInvocation(row.Package, row.Function, row.DataReaderUserId!.Value))
			.SingleOrDefaultAsync(ct);
		if (invocation is null)
		{
			return null;
		}
		var initiator = await db.Users.AsNoTracking()
			.Where(user => user.Id == invocation.InitiatingUserId && user.Email != TrustedServicePrincipals.LocalOperatorEmail
				&& (user.IsDefaultAdmin || user.IsExternalAdmin
				|| user.Role == "Owner" || user.AssignedProjectIds == null || user.AssignedProjectIds.Contains(projectId)))
			.Select(user => user.Role)
			.SingleOrDefaultAsync(ct);
		if (initiator is null)
		{
			return null;
		}
		var grants = await permissions.GetEffectivePermissionsForUserAsync(invocation.InitiatingUserId, initiator, ct);
		return grants.Contains(Permission.DataRead) && grants.Contains(Permission.JobsRun) ? invocation : null;
	}
}

using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Application.Features;
using PlaceContext.Application.SavedQueries;
using PlaceContext.Host.Auth;
using PlaceContext.Host.Controllers.Api;

namespace PlaceContext.Host.Tests;

public sealed class SdkDataApiTests
{
	[Fact]
	public void Requires_worker_auth_and_both_permissions_and_does_not_accept_raw_sql()
	{
		var gates = typeof(SdkDataController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>();
		Assert.Contains(gates, gate => gate.AuthenticationSchemes == ApiKeyAuthenticationHandler.SchemeName && gate.Policy == Permission.JobsRun);
		Assert.Contains(gates, gate => gate.Policy == Permission.DataRead);
		var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
		Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SdkDataRequest>(
			"""{"queryName":"approved","sql":"SELECT 1"}""", options));
		Assert.Equal("approved", JsonSerializer.Deserialize<SdkDataRequest>("""{"queryName":"approved"}""", options)!.QueryName);
	}

	[Fact]
	public async Task Operator_can_pin_a_revision_without_fetching_its_sql()
	{
		var project = Guid.NewGuid();
		var query = new SavedQueryRecord(Guid.NewGuid(), project, "address", "SELECT 'private-sentinel'",
			DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
		var controller = new SdkDataController(new Queries(query))
		{
			ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
		};
		var result = Assert.IsType<OkObjectResult>(await controller.SavedQueryRevisions(project));
		var revision = Assert.Single(Assert.IsType<SdkSavedQueryRevision[]>(result.Value));
		Assert.Equal(query.Id, revision.Id);
		Assert.Equal(SdkDataQueryGrant.Fingerprint(query.Sql), revision.SqlSha256);
		Assert.DoesNotContain("private-sentinel", JsonSerializer.Serialize(revision));
		var permission = Assert.Single(typeof(SdkDataController).GetMethod(nameof(SdkDataController.SavedQueryRevisions))!
			.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>());
		Assert.Equal(Permission.JobsEdit, permission.Policy);

		var prefix = SdkDataQueryOptions.SectionName + ":Grants:0:";
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			[prefix + "ProjectId"] = project.ToString(), [prefix + "Package"] = "sample",
			[prefix + "Function"] = "read", [prefix + "SavedQueryId"] = revision.Id.ToString(),
			[prefix + "SqlSha256"] = revision.SqlSha256,
		}).Build();
		var grant = Assert.Single(config.GetSection(SdkDataQueryOptions.SectionName).Get<SdkDataQueryOptions>()!.Grants);
		Assert.Equal(revision.Id, grant.SavedQueryId);
		Assert.Equal(revision.SqlSha256, grant.SqlSha256);
	}

	private sealed class Queries(SavedQueryRecord query) : IDispatcher
	{
		public Task<T> Query<T>(IQuery<T> request, CancellationToken ct = default)
		{
			Assert.Equal(query.ProjectId, Assert.IsType<ListSavedQueriesQuery>(request).ProjectId);
			return Task.FromResult((T)(object)new[] { query });
		}
		public Task<T> Send<T>(ICommand<T> command, CancellationToken ct = default) => throw new InvalidOperationException();
	}
}

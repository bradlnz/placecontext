using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PlaceContext.Application.Access.Models;
using PlaceContext.Application.CodeSync;
using PlaceContext.Application.Cqrs;
using PlaceContext.Host.Api;
using PlaceContext.Host.Auth;
using PlaceContext.Host.Controllers.Api;

namespace PlaceContext.Host.Tests;
public sealed class CodeSyncApiTests
{
    [Fact]
    public async Task Requires_management_authentication_and_preserves_explicit_overwrite()
    {
        var policies = typeof(CodeSyncController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>().ToArray();
        Assert.Contains(policies, p => p.AuthenticationSchemes == ApiKeyAuthenticationHandler.SchemeName);
        foreach (var permission in new[]
        {
            Permission.ProjectsView,
            Permission.JobsEdit,
            Permission.ChainsManage
        }

        )
        {
            Assert.Contains(policies, p => p.Policy == permission);
        }

        var dispatcher = new Commands();
        var controller = Controller(dispatcher);
        var project = Guid.NewGuid();
        var request = new SyncCodeRequest(1, "test", [], []);
        Assert.IsType<OkObjectResult>((await controller.Sync(project, request)).Result);
        Assert.Equal(project, dispatcher.Last!.ProjectId);
        Assert.False(dispatcher.Last.Overwrite);
        await controller.Sync(project, request, true);
        Assert.True(dispatcher.Last.Overwrite);
    }

    [Theory]
    [InlineData("conflict", 409)]
    [InlineData("invalid", 400)]
    [InlineData("missing", 404)]
    public async Task Returns_actionable_status_on_errors(string error, int status)
    {
        Exception exception = error switch
        {
            "conflict" => new CodeSyncConflictException("UI edits require explicit overwrite"),
            "invalid" => new ArgumentException("Invalid manifest"),
            _ => new KeyNotFoundException()};
        var response = await Controller(new Commands { Error = exception }).Sync(Guid.NewGuid(), new(1, "test", [], []));
        Assert.Equal(status, Assert.IsAssignableFrom<ObjectResult>(response.Result).StatusCode);
    }

    [Fact]
    public async Task Denies_inaccessible_project()
    {
        var response = await Controller(new Commands { Error = new UnauthorizedAccessException() }).Sync(Guid.NewGuid(), new(1, "test", [], []));
        Assert.IsType<ForbidResult>(response.Result);
    }

    private static CodeSyncController Controller(Commands dispatcher) => new(dispatcher)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext()
        }
    };
    private sealed class Commands : IDispatcher
    {
        public SyncCodeCommand? Last;
        public Exception? Error;
        public Task<T> Send<T>(ICommand<T> command, CancellationToken ct = default)
        {
            Last = Assert.IsType<SyncCodeCommand>(command);
            if (Error is not null)
            {
                throw Error;
            }

            return Task.FromResult((T)(object)new CodeSyncResult(Last.Manifest.Package, []));
        }

        public Task<T> Query<T>(IQuery<T> query, CancellationToken ct = default) => throw new InvalidOperationException();
    }
}

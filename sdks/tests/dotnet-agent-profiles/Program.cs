using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using PlaceContext.Sdk;

static void Check(bool condition, string message)
{
	if (!condition) throw new InvalidOperationException(message);
}

var app = new PlaceContextApp("reports").Register<Reviewer>().Register<Worker>().Register<Report>();
var manifest = app.Manifest();
Check(manifest["version"]!.GetValue<int>() == 7, "Expected v7 profiles");
var byKey = manifest["agents"]!.AsArray().ToDictionary(agent => agent!["key"]!.GetValue<string>());
Check(byKey["worker"]!["parentKey"]!.GetValue<string>() == "reviewer", "Expected stable parent binding");
Check(byKey["worker"]!["workflowAccess"]!.GetValue<string>() == "none", "Expected least privilege");
Check(byKey["worker"]!["mcpConnectionIds"]!.AsArray().Count == 0, "Must not inherit MCP");
Check(manifest["workflows"]![0]!["steps"]![0]!["agentKey"]!.GetValue<string>() == "worker", "Expected stable step reference");
Check(new PlaceContextApp("legacy").Manifest()["version"]!.GetValue<int>() == 1, "Legacy transport contract changed");

try
{
	new PlaceContextApp("cycle").Register<Cycle>().Manifest();
	throw new InvalidOperationException("Expected client-side cycle rejection");
}
catch (ArgumentException ex) when (ex.Message.Contains("cycles", StringComparison.Ordinal)) { }

// Exercise the same client entry point as a real sync, with an isolated loopback assertion sink.
var probe = new TcpListener(IPAddress.Loopback, 0);
probe.Start();
var port = ((IPEndPoint)probe.LocalEndpoint).Port;
probe.Stop();
using var listener = new HttpListener();
var origin = $"http://127.0.0.1:{port}/";
listener.Prefixes.Add(origin);
listener.Start();
var project = Guid.NewGuid();
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var request = app.SyncAsync(origin, project, "pct_fake_test_only", ct: deadline.Token);
var context = await listener.GetContextAsync().WaitAsync(deadline.Token);
var parsed = await JsonNode.ParseAsync(context.Request.InputStream, cancellationToken: deadline.Token);
Check(context.Request.Url!.AbsolutePath == $"/api/v1/projects/{project}/code/sync", "Expected scoped sync endpoint");
Check(JsonNode.DeepEquals(parsed, manifest), "Sync sent a different manifest");
await context.Response.OutputStream.WriteAsync("{}"u8.ToArray(), deadline.Token);
context.Response.Close();
await request;
Console.WriteLine("Agent profile declaration and sync passed.");

[Agent("reviewer", Name = "Reviewer", Instructions = "Review findings")]
[ChildAgent("worker")]
sealed class Reviewer { }

[Agent("worker", Name = "Worker")]
[ParentAgent("reviewer")]
sealed class Worker { }

[Agent("cycle")]
[ParentAgent("cycle")]
sealed class Cycle { }

[Workflow("report")]
sealed class Report
{
	[Step("execute")]
	[AgentTask("worker_task", "Summarise the report", "summary", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "test", AgentKey = "worker")]
	public static void Execute() { }
}

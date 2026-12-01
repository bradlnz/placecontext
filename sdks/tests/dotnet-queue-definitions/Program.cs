using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using PlaceContext.Sdk;

static void Check(bool condition, string message)
{
	if (!condition)
		throw new InvalidOperationException(message);
}

static void Reject(Action build, string fragment)
{
	try
	{
		build();
	}
	catch (ArgumentException error) when (error.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase))
	{
		return;
	}
	throw new InvalidOperationException($"Expected an argument error containing '{fragment}'.");
}

var app = new PlaceContextApp("reports").Register<Report>();
var manifest = app.Manifest();
Check(manifest["version"]!.GetValue<int>() == 5, "Queues require manifest v5.");
var byKey = manifest["queues"]!.AsArray().ToDictionary(queue => queue!["key"]!.GetValue<string>());
Check(byKey.Count == 2, "One workflow can declare multiple queues.");
Check(JsonNode.DeepEquals(byKey["intake"], JsonNode.Parse("""
	{"key":"intake","workflow":"report","name":"intake","enabled":false,"messageTtlSeconds":86400,
	"receiptRetentionDays":30,"maxAttempts":3,"retryDelaySeconds":3,"deliveryDelaySeconds":0}
	""")), "Queue wire defaults differ.");
Check(JsonNode.DeepEquals(byKey["review"], JsonNode.Parse("""
	{"key":"review","workflow":"report","name":"Needs review","enabled":true,"messageTtlSeconds":3600,
	"receiptRetentionDays":7,"maxAttempts":5,"retryDelaySeconds":30,"deliveryDelaySeconds":10}
	""")), "Queue wire overrides differ.");
Check(manifest["workflows"]![0]!["steps"]![0]!["delaySeconds"]!.GetValue<int>() == 2,
	"Queue declarations must not hide durable step delays.");
var legacy = new PlaceContextApp("legacy").Manifest();
Check(legacy["version"]!.GetValue<int>() == 1 && !legacy.ContainsKey("queues"), "Legacy shape changed.");
var withAgent = app.Register<Reviewer>().Manifest();
Check(withAgent["version"]!.GetValue<int>() == 7 && JsonNode.DeepEquals(withAgent["queues"], manifest["queues"]),
	"Agent profiles must use v7 without dropping queues.");

Reject(() => new PlaceContextApp("orphan").Register<Orphan>(), "requires a [Workflow]");
Reject(() => new PlaceContextApp("duplicate").Register<DuplicateKeys>().Manifest(), "duplicate queue key");
Reject(() => new PlaceContextApp("duplicate").Register<DuplicateNames>().Manifest(), "queue names");
Reject(() => new PlaceContextApp("invalid").Register<BadKey>().Manifest(), "queue keys");
Reject(() => new PlaceContextApp("invalid").Register<BadSettings>().Manifest(), "MessageTtlSeconds");

var probe = new TcpListener(IPAddress.Loopback, 0);
probe.Start();
var port = ((IPEndPoint)probe.LocalEndpoint).Port;
probe.Stop();
var origin = $"http://127.0.0.1:{port}/";
using var listener = new HttpListener();
listener.Prefixes.Add(origin);
listener.Start();
var project = Guid.NewGuid();
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
var request = app.SyncAsync(origin, project, "pct_fake_test_only", ct: deadline.Token);
var context = await listener.GetContextAsync().WaitAsync(deadline.Token);
var payload = await JsonNode.ParseAsync(context.Request.InputStream, cancellationToken: deadline.Token);
Check(context.Request.Url!.AbsolutePath == $"/api/v1/projects/{project}/code/sync", "Expected project-scoped sync.");
Check(JsonNode.DeepEquals(payload, withAgent), "Sync sent different queue definitions.");
await context.Response.OutputStream.WriteAsync("{}"u8.ToArray(), deadline.Token);
context.Response.Close();
await request;
Console.WriteLine("Queue definition and sync contract passed.");

[Workflow("report")]
[Queue("intake")]
[Queue("review", Name = "  Needs review ", Enabled = true, MessageTtlSeconds = 3600, ReceiptRetentionDays = 7,
	MaxAttempts = 5, RetryDelaySeconds = 30, DeliveryDelaySeconds = 10)]
sealed class Report
{
	[Job("prepare"), Step("prepare", DelaySeconds = 2)]
	public static object Prepare() => new { ready = true };
}

[Agent("reviewer")]
sealed class Reviewer { }

[Queue("orphan")]
sealed class Orphan { }

[Workflow("duplicate"), Queue("same"), Queue("same")]
sealed class DuplicateKeys
{
	[Job("prepare"), Step(1)]
	public static void Prepare() { }
}

[Workflow("duplicate"), Queue("one", Name = "Same"), Queue("two", Name = " same ")]
sealed class DuplicateNames
{
	[Job("prepare"), Step(1)]
	public static void Prepare() { }
}

[Workflow("invalid"), Queue("1invalid")]
sealed class BadKey
{
	[Job("prepare"), Step(1)]
	public static void Prepare() { }
}

[Workflow("invalid"), Queue("ttl", MessageTtlSeconds = 0)]
sealed class BadSettings
{
	[Job("prepare"), Step(1)]
	public static void Prepare() { }
}

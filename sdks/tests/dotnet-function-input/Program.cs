using System.Text.Json;
using PlaceContext.Sdk;

var sdk = new PlaceContextApp("function-input").Register<Pipeline>();
var manifest = sdk.Manifest();
var jobs = manifest["jobs"]!.AsArray();
var consume = jobs.Single(job => job!["key"]!.GetValue<string>() == "consume")!;
Check(consume["parameters"]!.AsArray().Select(item => item!["name"]!.GetValue<string>())
	.SequenceEqual(new[] { "currency", "note" }), "Only caller-facing named inputs belong in the manifest.");

IFunctionInput retained;
using (var payload = JsonDocument.Parse("""{"customer":{"id":17},"note":null,"input":"untrusted","quantity":4}"""))
{
	var result = await sdk.InvokeAsync("consume", payload.RootElement);
	retained = (IFunctionInput)result!;
}
Check(retained.Data.GetProperty("currency").GetString() == "AUD", "The job default should appear in the snapshot.");
Check(retained.Data.GetProperty("note").ValueKind == JsonValueKind.Null, "Explicit input null should override the default.");
Check(retained.Data.GetProperty("input").GetString() == "untrusted", "A matching payload key must not replace the injected parameter.");
Check(retained.Read<OrderPayload>() is { Customer.Id: 17, Quantity: 4 }, "A DTO should read nested earlier output.");

using var empty = JsonDocument.Parse("{}");
var snapshot = (JsonElement)(await sdk.InvokeAsync("snapshot", empty.RootElement))!;
Check(!snapshot.EnumerateObject().Any(), "A function with no incoming values should get an empty object.");
Console.WriteLine(".NET function input contract passed.");

static void Check(bool value, string reason)
{
	if (!value) throw new InvalidOperationException(reason);
}

sealed record Customer(int Id);
sealed record OrderPayload(Customer Customer, int Quantity);

[Workflow("orders")]
sealed class Pipeline
{
	[Job("consume"), Step("consume", NextStep = "snapshot")]
	public static IFunctionInput Consume(IFunctionInput input, string currency = "AUD", string? note = "default")
		=> currency == "AUD" && note is null ? input : throw new InvalidOperationException("Explicit inputs changed.");

	[Job("snapshot"), Step("snapshot")]
	public static JsonElement Snapshot(FunctionInput input) => input.Data;
}

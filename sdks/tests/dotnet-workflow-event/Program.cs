using System.Text.Json;
using PlaceContext.Sdk;

var sdk = new PlaceContextApp("function-event").Register<Pipeline>();
var manifest = sdk.Manifest();
var jobs = manifest["jobs"]!.AsArray();
var consume = jobs.Single(job => job!["key"]!.GetValue<string>() == "consume")!;
Check(consume["parameters"]!.AsArray().Select(item => item!["name"]!.GetValue<string>())
	.SequenceEqual(new[] { "currency", "note" }), "Only caller-facing named inputs belong in the manifest.");

PlaceContextEvent<JsonElement> retained;
using (var payload = JsonDocument.Parse("""{"customer":{"id":17},"note":null,"quantity":4,"input":"untrusted"}"""))
{
	var result = await sdk.InvokeAsync("consume", payload.RootElement);
	retained = (PlaceContextEvent<JsonElement>)result!;
	var typed = (OrderPayload)(await sdk.InvokeAsync("typed", payload.RootElement))!;
	Check(typed is { Customer.Id: 17, Quantity: 4 }, "An awaited handler should read typed earlier output.");
}
Check(retained.Data.GetProperty("currency").GetString() == "AUD", "The job default should appear in the event.");
Check(retained.Data.GetProperty("note").ValueKind == JsonValueKind.Null, "Explicit input null should override the default.");
Check(retained.Data.GetProperty("input").GetString() == "untrusted", "A matching JSON key must not replace the injected event.");

using var empty = JsonDocument.Parse("{}");
var snapshot = (JsonElement)(await sdk.InvokeAsync("snapshot", empty.RootElement))!;
Check(!snapshot.EnumerateObject().Any(), "A function with no incoming values should get an empty object.");
Check(await sdk.InvokeAsync("wait", empty.RootElement) is null, "A non-generic ValueTask should complete without a result.");
Console.WriteLine(".NET workflow event contract passed.");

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
	public static PlaceContextEvent<JsonElement> Consume(PlaceContextEvent<JsonElement> input, string currency = "AUD", string? note = "default")
		=> currency == "AUD" && note is null ? input : throw new InvalidOperationException("Explicit inputs changed.");

	[Job("snapshot"), Step("snapshot")]
	public static JsonElement Snapshot(PlaceContextEvent<JsonElement> input) => input.Data;

	[Job("typed")]
	public static async ValueTask<OrderPayload> Typed(PlaceContextEvent<OrderPayload> input)
	{
		await Task.Yield();
		return input.Data;
	}

	[Job("wait")]
	public static async ValueTask Wait(PlaceContextEvent<JsonElement> input)
	{
		await Task.Yield();
		if (input.Data.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("No input object.");
	}
}

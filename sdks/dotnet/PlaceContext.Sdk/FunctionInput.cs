using System.Text.Json;
using System.Text.Json.Nodes;

namespace PlaceContext.Sdk;

/// <summary>The effective JSON input to this function, including earlier workflow output.</summary>
public interface IFunctionInput
{
	/// <summary>A read-only snapshot of the input object.</summary>
	JsonElement Data { get; }

	/// <summary>Read the input as a DTO using the SDK's JSON naming conventions.</summary>
	T? Read<T>();
}

/// <summary>Read-only implementation base for the SDK's injected function input.</summary>
public abstract class FunctionInput : IFunctionInput
{
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

	protected FunctionInput(JsonElement data)
	{
		if (data.ValueKind != JsonValueKind.Object)
			throw new ArgumentException("Function input must be a JSON object.", nameof(data));
		Data = data.Clone();
	}

	public JsonElement Data { get; }

	public T? Read<T>() => Data.Deserialize<T>(Json);

	internal static FunctionInput From(JsonElement input, JsonObject defaults)
	{
		if (defaults.Count == 0)
			return new Snapshot(input);

		var effective = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
		foreach (var entry in defaults)
			effective[entry.Key] = JsonSerializer.SerializeToElement(entry.Value, Json);
		foreach (var entry in input.EnumerateObject())
			effective[entry.Name] = entry.Value;
		return new Snapshot(JsonSerializer.SerializeToElement(effective, Json));
	}

	private sealed class Snapshot(JsonElement data) : FunctionInput(data);
}

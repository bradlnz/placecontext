namespace PlaceContext.Sdk;

/// <summary>The effective workflow input for the current function.</summary>
/// <typeparam name="T">The payload type, or JsonElement to read the raw JSON object.</typeparam>
public sealed class PlaceContextEvent<T>(T data)
{
	/// <summary>The starting input and accumulated earlier workflow output, with job defaults applied.</summary>
	public T Data { get; } = data;
}

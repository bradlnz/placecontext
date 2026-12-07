using System.Text.Json;
using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Features;

internal static class MappedDataLabels
{
	public static string Serialize(IReadOnlyList<string>? fixedLabels, JsonElement? source)
	{
		var labels = new List<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);

		void Add(string? value)
		{
			if (labels.Count < DataLabel.MaxPerRow && DataLabel.Normalize(value) is { } label && seen.Add(label))
				labels.Add(label);
		}

		foreach (var label in fixedLabels ?? []) Add(label);
		if (source is { ValueKind: JsonValueKind.String } text)
			Add(text.GetString());
		else if (source is { ValueKind: JsonValueKind.Array } array)
		{
			foreach (var item in array.EnumerateArray())
			{
				if (labels.Count == DataLabel.MaxPerRow) break;
				if (item.ValueKind == JsonValueKind.String) Add(item.GetString());
			}
		}

		return JsonSerializer.Serialize(labels);
	}
}

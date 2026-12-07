namespace PlaceContext.Domain.ValueObjects;

/// <summary>A bounded, normalized tag on a mapped data row.</summary>
public static class DataLabel
{
	public const int MaxPerRow = 32;
	public const int MaxLength = 80;

	public static string? Normalize(string? input)
	{
		var label = input?.Trim();
		return label is { Length: > 0 and <= MaxLength } && !label.Any(char.IsControl)
			? label.ToLowerInvariant()
			: null;
	}

	public static IReadOnlyList<string>? NormalizeFixed(IReadOnlyList<string>? labels)
	{
		if (labels is null or { Count: 0 }) return null;
		if (labels.Count > MaxPerRow)
			throw new ArgumentException($"Use at most {MaxPerRow} fixed labels per mapping field.");

		return labels.Select(label => Normalize(label)
				?? throw new ArgumentException($"Labels must contain 1 to {MaxLength} characters and no control characters."))
			.Distinct(StringComparer.Ordinal).ToArray();
	}
}

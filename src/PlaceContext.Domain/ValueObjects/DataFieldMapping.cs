namespace PlaceContext.Domain.ValueObjects;

/// <summary>
/// One column of a <see cref="Entities.DataMapping"/>: the value at <paramref name="SourcePath"/>
/// (a dot-path into an ingested record, e.g. "price" or "meta.city") lands in target column
/// <paramref name="Column"/> of the declared <paramref name="Type"/> (a project-data column type
/// such as "text", "integer", "numeric", "boolean", "timestamptz"). Use <c>$</c> to map the
/// complete current record or scalar result. Objects and arrays are preserved as JSON text in the
/// declared column, so nested payloads remain usable without uncontrolled schema expansion.
/// </summary>
public sealed record DataFieldMapping(string SourcePath, string Column, string Type, IReadOnlyList<string>? FixedLabels = null)
{
	public const string LabelsType = "labels";
	public bool IsLabels => string.Equals(Type, LabelsType, StringComparison.OrdinalIgnoreCase);

	private static readonly string[] ReservedColumns = ["ingested_at", "run_id", "source_kind", "source_id", "mapping_id"];

    public DataFieldMapping ThrowIfInvalid()
    {
        if (!IsLabels && string.IsNullOrWhiteSpace(SourcePath))
        {
            throw new ArgumentException("A field mapping needs a source path.");
        }
        if (string.IsNullOrWhiteSpace(Column))
        {
            throw new ArgumentException("A field mapping needs a target column.");
        }
        if (string.IsNullOrWhiteSpace(Type))
        {
            throw new ArgumentException("A field mapping needs a column type.");
        }
		if (IsLabels)
		{
			if (ReservedColumns.Contains(Column, StringComparer.OrdinalIgnoreCase))
				throw new ArgumentException($"'{Column}' is reserved for mapping provenance. Choose a different label column.");
			var labels = DataLabel.NormalizeFixed(FixedLabels);
			if (string.IsNullOrWhiteSpace(SourcePath) && labels is null)
				throw new ArgumentException("Add a label source path, fixed labels, or both.");
			return this with { Type = LabelsType, SourcePath = SourcePath?.Trim() ?? "", FixedLabels = labels };
		}
		if (FixedLabels is { Count: > 0 })
			throw new ArgumentException("Fixed labels are only allowed on a labels field.");
        return this;
    }
}

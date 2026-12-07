using PlaceContext.Domain.ValueObjects;

namespace PlaceContext.Application.Tests;

public sealed class DataLabelValidationTests
{
	[Fact]
	public void Fixed_labels_are_normalized_and_can_be_used_without_a_source_path()
	{
		var field = new DataFieldMapping("", "data_labels", "Labels", [" Imported ", "NEEDS REVIEW", "imported"])
			.ThrowIfInvalid();

		Assert.Equal("labels", field.Type);
		Assert.Equal(new[] { "imported", "needs review" }, field.FixedLabels);
	}

	[Theory]
	[InlineData("", "data_labels", "labels")]
	[InlineData("tags", "run_id", "labels")]
	[InlineData("tags", "mapping_id", "LABELS")]
	public void Invalid_label_mappings_are_rejected(string sourcePath, string column, string type)
		=> Assert.Throws<ArgumentException>(() => new DataFieldMapping(sourcePath, column, type).ThrowIfInvalid());

	[Fact]
	public void Fixed_labels_cannot_be_attached_to_non_label_fields()
		=> Assert.Throws<ArgumentException>(() => new DataFieldMapping("source", "dest", "text", ["tag"]).ThrowIfInvalid());

	[Fact]
	public void Fixed_label_limits_are_validated()
	{
		Assert.Throws<ArgumentException>(() => DataLabel.NormalizeFixed([new string('x', 81)]));
		Assert.Throws<ArgumentException>(() => DataLabel.NormalizeFixed(Enumerable.Range(0, 33).Select(i => $"tag {i}").ToArray()));
		Assert.Throws<ArgumentException>(() => DataLabel.NormalizeFixed(["test\nstaged"]));
	}
}

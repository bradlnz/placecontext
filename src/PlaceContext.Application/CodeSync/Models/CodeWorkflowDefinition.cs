namespace PlaceContext.Application.CodeSync;
public sealed record CodeWorkflowDefinition(string Key, string Name, string? Description, IReadOnlyList<CodeWorkflowStep> Steps);

namespace PlaceContext.Application.CodeSync;
public sealed record CodeRunReference(string Kind, Guid DefinitionId, Guid RunId, Guid TrackingId, string Status);

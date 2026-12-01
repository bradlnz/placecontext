namespace PlaceContext.Application.CodeSync;

public sealed record CodeQueueDefinition(string Key, string Workflow, string Name, bool Enabled = false,
	int MessageTtlSeconds = 86400, int ReceiptRetentionDays = 30, int MaxAttempts = 3,
	int RetryDelaySeconds = 3, int DeliveryDelaySeconds = 0)
{
	public const int ManifestVersion = 5;
}

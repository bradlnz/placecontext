namespace PlaceContext.Application.Jobs;

public sealed record ChainQueueDefinition(Guid Id, Guid ProjectId, Guid ChainId, string Name, bool Enabled,
	DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int MessageTtlSeconds = 86400, int ReceiptRetentionDays = 30, int MaxAttempts = 3, int RetryDelaySeconds = 3, int DeliveryDelaySeconds = 0)
{
	public static string ValidateSettings(string name, int messageTtlSeconds, int receiptRetentionDays, int maxAttempts, int retryDelaySeconds, int deliveryDelaySeconds)
	{
		if (messageTtlSeconds is < 1 or > 604800)
		{
			throw new ArgumentException("Message TTL must be between 1 and 604,800 seconds (7 days).");
		}
		if (receiptRetentionDays is < 1 or > 365)
		{
			throw new ArgumentException("Receipt retention must be between 1 and 365 days.");
		}
		if (maxAttempts is < 1 or > 10)
		{
			throw new ArgumentException("Maximum attempts must be between 1 and 10, including the first attempt.");
		}
		if (retryDelaySeconds is < 1 or > 86400)
		{
			throw new ArgumentException("Retry delay must be between 1 and 86,400 seconds.");
		}
		if (deliveryDelaySeconds is < 0 or > 604800)
		{
			throw new ArgumentException("Delivery delay must be between 0 and 604,800 seconds (7 days).");
		}
		name = name?.Trim() ?? string.Empty;
		if (name.Length is < 1 or > 120)
		{
			throw new ArgumentException("Queue name must contain 1–120 characters.");
		}
		return name;
	}
}

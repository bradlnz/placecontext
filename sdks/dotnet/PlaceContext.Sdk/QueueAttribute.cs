using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PlaceContext.Sdk;

/// <summary>Declare a code-managed queue targeting the annotated workflow.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class QueueAttribute(string key) : Attribute
{
	public string Key { get; } = key;
	public string? Name { get; set; }
	public bool Enabled { get; set; }
	public int MessageTtlSeconds { get; set; } = 86_400;
	public int ReceiptRetentionDays { get; set; } = 30;
	public int MaxAttempts { get; set; } = 3;
	public int RetryDelaySeconds { get; set; } = 3;
	public int DeliveryDelaySeconds { get; set; }

	internal JsonObject Definition(string workflow, HashSet<string> names)
	{
		if (Key is null || !Regex.IsMatch(Key, @"\A[a-zA-Z][a-zA-Z0-9_.-]{0,119}\z"))
			throw new ArgumentException("Queue keys must start with a letter and may contain up to 120 letters, digits, dots, underscores or hyphens.");
		var name = (Name ?? Key).Trim();
		if (name.Length is < 1 or > 120 || !names.Add(name))
			throw new ArgumentException("Queue names must be unique within the manifest and contain 1–120 characters.");
		ValidateRange(MessageTtlSeconds, 1, 604_800, nameof(MessageTtlSeconds));
		ValidateRange(ReceiptRetentionDays, 1, 365, nameof(ReceiptRetentionDays));
		ValidateRange(MaxAttempts, 1, 10, nameof(MaxAttempts));
		ValidateRange(RetryDelaySeconds, 1, 86_400, nameof(RetryDelaySeconds));
		ValidateRange(DeliveryDelaySeconds, 0, 604_800, nameof(DeliveryDelaySeconds));
		return new JsonObject
		{
			["key"] = Key,
			["workflow"] = workflow,
			["name"] = name,
			["enabled"] = Enabled,
			["messageTtlSeconds"] = MessageTtlSeconds,
			["receiptRetentionDays"] = ReceiptRetentionDays,
			["maxAttempts"] = MaxAttempts,
			["retryDelaySeconds"] = RetryDelaySeconds,
			["deliveryDelaySeconds"] = DeliveryDelaySeconds
		};
	}

	private static void ValidateRange(int value, int minimum, int maximum, string name)
	{
		if (value < minimum || value > maximum)
			throw new ArgumentOutOfRangeException(name, $"Queue {name} must be between {minimum} and {maximum}.");
	}
}

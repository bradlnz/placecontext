using PlaceContext.Sdk;

[Workflow("order", Name = "SDK order approval (.NET)")]
public class Orders
{
	[Job("prepare"), Step("prepare", NextStep = "review")]
	public static PreparedOrder Prepare(string customer = "Ada", int quantity = 2)
		=> new(customer, quantity);

	[Step("approval", NextStep = "complete")]
	[HumanInTheLoop("approval", "Approve this order?", "approved", ResponseType = "yesNo")]
	public static void Approval() { }

	[Step("review", NextStep = "approval")]
	[AgentInTheLoop("review", "Review this order and explain any concerns.", "review", Provider = "external")]
	public static void Review() { }

	[Job("complete"), Step("complete", When = "eq:approved:true", NextStep = "$end", ElseStep = "decline")]
	public static OrderResult Complete(string customer = "Ada", bool approved = false)
		=> new(customer, approved, "complete");

	[Job("decline"), Step("decline", NextStep = "$end")]
	public static OrderResult Decline(string customer = "Ada")
		=> new(customer, false, "declined");

	public sealed record PreparedOrder(string Customer, int Quantity);
	public sealed record OrderResult(string Customer, bool Approved, string Status);
}

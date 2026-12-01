using PlaceContext.Sdk;

[Workflow("order", Name = "SDK order approval (.NET)")]
public class Orders
{
    [Job("prepare"), Step("prepare", NextStep = "review")]
    public static object Prepare(string customer = "Ada", int quantity = 2)
        => new { customer, quantity };

    [Step("approval", NextStep = "complete")]
    [HumanInTheLoop("approval", "Approve this order?", "approved", ResponseType = "yesNo")]
    public static void Approval() { }

    [Step("review", NextStep = "approval")]
    [AgentInTheLoop("review", "Review this order and explain any concerns.", "review", Provider = "external")]
    public static void Review() { }

    [Job("complete"), Step("complete", When = "eq:approved:true", NextStep = "$end", ElseStep = "decline")]
    public static Task<object> Complete(string customer = "Ada", bool approved = false)
        => Task.FromResult<object>(new { customer, approved, status = "complete" });

    [Job("decline"), Step("decline", NextStep = "$end")]
    public static object Decline(string customer = "Ada")
        => new { customer, approved = false, status = "declined" };
}

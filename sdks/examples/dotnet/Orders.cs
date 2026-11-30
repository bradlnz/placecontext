using PlaceContext.Sdk;

[Workflow("order", Name = "SDK order approval (.NET)")]
public class Orders
{
    [Job("prepare"), Step(1)]
    public static object Prepare(string customer = "Ada", int quantity = 2)
        => new { customer, quantity };

    [Step(3)]
    [HumanInTheLoop("approval", "Approve this order?", "approved", ResponseType = "yesNo")]
    public static void Approval() { }

    [Step(2)]
    [AgentInTheLoop("review", "Review this order and explain any concerns.", "review", Provider = "external")]
    public static void Review() { }

    [Job("complete"), Step(4, When = "eq:approved:true")]
    public static Task<object> Complete(string customer = "Ada", bool approved = false)
        => Task.FromResult<object>(new { customer, approved, status = "complete" });

}

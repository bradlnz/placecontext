using PlaceContext.Sdk;

var simple = new PlaceContextApp("orders").Register<Child>().Manifest();
Require(simple["version"]!.GetValue<int>() == 2, "Existing manifest version");
var app = new PlaceContextApp("orders").Register<Parent>();
try
{
	_ = app.Manifest();
	throw new InvalidOperationException("Undeclared child accepted");
}
catch (ArgumentException) { }

var manifest = app.Register<Child>().Manifest();
Require(manifest["version"]!.GetValue<int>() == 8, "Nested manifest version");
var parent = manifest["workflows"]!.AsArray().Single(workflow => (string?)workflow!["key"] == "orders");
var step = parent!["steps"]![0]!;
Require((string?)step["type"] == "subWorkflow" && (string?)step["childWorkflow"] == "review-details"
	&& (string?)step["key"] == "check" && (string?)step["nextStep"] == "$end" && step["job"] is null, "Nested step wire shape");
Require(manifest["jobs"]!.AsArray().Count == 1, "Sub-workflow marker is not a callable job");

static void Require(bool condition, string message)
{
	if (!condition)
		throw new InvalidOperationException(message);
}

[Workflow("orders")]
sealed class Parent
{
	[SubWorkflow("orders-nested-action", "review-details"), Step("check")]
	public static void Check() => throw new InvalidOperationException("Declaration only");
}

[Workflow("review-details")]
sealed class Child
{
	[Job("prepare-details"), Step("prepare")]
	public static object Prepare() => new { checkedOrder = true };
}

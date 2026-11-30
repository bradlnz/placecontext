using PlaceContext.Sdk;

[Workflow("cancellation", Name = "SDK cancellation (.NET)")]
public class CancellationExample
{
    [Job("wait"), Step(1)]
    public static async Task<object> Wait(CancellationToken cancellation, int seconds = 60)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds), cancellation);
        return new { finished = true };
    }

}

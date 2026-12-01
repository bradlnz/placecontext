import io.placecontext.sdk.*;
import java.util.Map;

@Workflow(value="cancellation", name="SDK cancellation (Java)")
public class CancellationExample {
    @Step(key = "wait", nextStep = "$end")
    @Job("wait")
    public static Object waitForCancellation(CancellationToken cancellation, @Input(defaultJson="60") int seconds) throws InterruptedException {
        for (int i = 0; i < seconds; i++) { cancellation.throwIfCancellationRequested(); Thread.sleep(1000); }
        return Map.of("finished", true);
    }
}

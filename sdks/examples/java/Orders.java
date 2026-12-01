import io.placecontext.sdk.*;
import java.util.*;
import java.util.concurrent.CompletableFuture;

@Workflow(value="order", name="SDK order approval (Java)")
public class Orders {
    public static void main(String[] args) throws Exception { new PlaceContextApp("orders-java").register(Orders.class).register(CancellationExample.class).run(args); }

    @Step(key="prepare", nextStep="review")
    @Job("prepare")
    public static Object prepare(@Input(defaultJson="\"Ada\"") String customer, @Input(defaultJson="2") int quantity) {
        return Map.of("customer", customer, "quantity", quantity);
    }

    @Step(key="review", nextStep="approval")
    @AgentInTheLoop(value="review", instructions="Review this order and explain any concerns.", responseField="review", provider="external")
    public static void review() { }

    @Step(key="approval", nextStep="complete")
    @HumanInTheLoop(value="approval", instructions="Approve this order?", responseField="approved", responseType="yesNo")
    public static void approval() { }

    @Step(key="complete", when="eq:approved:true", nextStep="$end", elseStep="decline")
    @Job("complete")
    public static CompletableFuture<Object> complete(@Input(defaultJson="\"Ada\"") String customer, @Input(defaultJson="false") boolean approved) {
        return CompletableFuture.completedFuture(Map.of("customer", customer, "approved", approved, "status", "complete"));
    }

    @Step(key="decline", nextStep="$end")
    @Job("decline")
    public static Object decline(@Input(defaultJson="\"Ada\"") String customer) {
        return Map.of("customer", customer, "approved", false, "status", "declined");
    }
}

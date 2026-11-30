import io.placecontext.sdk.*;
import java.util.*;
import java.util.concurrent.CompletableFuture;

@Workflow(value="order", name="SDK order approval (Java)")
public class Orders {
    public static void main(String[] args) throws Exception { new PlaceContextApp("orders-java").register(Orders.class).register(CancellationExample.class).run(args); }

    @Step(1)
    @Job("prepare")
    public static Object prepare(@Input(defaultJson="\"Ada\"") String customer, @Input(defaultJson="2") int quantity) {
        return Map.of("customer", customer, "quantity", quantity);
    }

    @Step(2)
    @AgentInTheLoop(value="review", instructions="Review this order and explain any concerns.", responseField="review", provider="external")
    public static void review() { }

    @Step(3)
    @HumanInTheLoop(value="approval", instructions="Approve this order?", responseField="approved", responseType="yesNo")
    public static void approval() { }

    @Step(value=4, when="eq:approved:true")
    @Job("complete")
    public static CompletableFuture<Object> complete(@Input(defaultJson="\"Ada\"") String customer, @Input(defaultJson="false") boolean approved) {
        return CompletableFuture.completedFuture(Map.of("customer", customer, "approved", approved, "status", "complete"));
    }

}

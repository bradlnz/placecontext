package io.placecontext.sdk;

import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
public @interface AgentTask {
    String value();
    String instructions();
    String responseField();
    String connectionId();
    String model();
    String agentId() default "";
}

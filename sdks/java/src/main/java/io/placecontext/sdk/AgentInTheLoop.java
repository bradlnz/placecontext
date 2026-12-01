package io.placecontext.sdk;

import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
public @interface AgentInTheLoop {
    String value();
    String instructions();
    String responseField();
    String provider() default "automatic";
    String connectionId() default "";
    String model() default "";
    String agentId() default "";
	/** References an agent declared in this SDK package, instead of an agent ID. */
	String agentKey() default "";
}

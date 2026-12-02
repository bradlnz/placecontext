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
	/** References an agent declared in this SDK package, instead of an agent ID. */
	String agentKey() default "";
	/** Optional restriction to one existing MCP connection. */
	McpBinding[] mcp() default {};
}

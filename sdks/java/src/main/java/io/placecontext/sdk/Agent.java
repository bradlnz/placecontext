package io.placecontext.sdk;

import java.lang.annotation.*;

/** Declares a project agent profile, distinct from an agent workflow step. */
@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.TYPE)
public @interface Agent {
	/** Stable key within this package. */
	String value();
	String name() default "";
	String instructions() default "";
	String modelConnectionId() default "";
	String model() default "";
	String workflowAccess() default "none";
	String tableAccess() default "none";
	String sourceAccess() default "none";
	String artifactAccess() default "none";
	String[] workflowKeys() default {};
	String[] mcpConnectionIds() default {};
	String[] sourceCapabilities() default {};
}

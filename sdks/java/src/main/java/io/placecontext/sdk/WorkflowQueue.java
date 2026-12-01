package io.placecontext.sdk;

import java.lang.annotation.*;

/** Declares a queue that submits messages to a workflow in the same SDK package. */
@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.TYPE)
@Repeatable(WorkflowQueue.List.class)
public @interface WorkflowQueue {
	String value();
	String workflow();
	String name() default "";
	boolean enabled() default false;
	int messageTtlSeconds() default 86_400;
	int receiptRetentionDays() default 30;
	int maxAttempts() default 3;
	int retryDelaySeconds() default 3;
	int deliveryDelaySeconds() default 0;

	@Retention(RetentionPolicy.RUNTIME)
	@Target(ElementType.TYPE)
	@interface List {
		WorkflowQueue[] value();
	}
}

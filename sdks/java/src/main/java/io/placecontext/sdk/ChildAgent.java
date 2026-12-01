package io.placecontext.sdk;

import java.lang.annotation.*;

/** References a child agent profile declared in the same SDK package. */
@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.TYPE)
@Repeatable(ChildAgent.List.class)
public @interface ChildAgent {
	String value();

	@Retention(RetentionPolicy.RUNTIME)
	@Target(ElementType.TYPE)
	@interface List {
		ChildAgent[] value();
	}
}

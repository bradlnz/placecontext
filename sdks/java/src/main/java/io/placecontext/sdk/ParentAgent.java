package io.placecontext.sdk;

import java.lang.annotation.*;

/** References a parent agent profile declared in the same SDK package. */
@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.TYPE)
public @interface ParentAgent {
	String value();
}

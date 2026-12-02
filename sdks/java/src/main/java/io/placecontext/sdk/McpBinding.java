package io.placecontext.sdk;

import java.lang.annotation.*;

/** Literal tool allowlist on one existing MCP connection. */
@Retention(RetentionPolicy.RUNTIME)
@Target({})
public @interface McpBinding {
	String connectionId();
	String[] tools();
}

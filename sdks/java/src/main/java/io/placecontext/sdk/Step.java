package io.placecontext.sdk;
import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
@Repeatable(Steps.class)
public @interface Step {
	/** Legacy numeric order. Use {@link #key()} for new workflows; do not mix the two. */
	int value() default 0;
	/** Stable string step key within this workflow. */
	String key() default "";
	/** Next string step key on success, or $end. */
	String nextStep() default "";
	/** Next string step key when the condition is false, or $end. */
	String elseStep() default "";
	String when() default "";
	int delaySeconds() default 0;
	int responseTimeoutSeconds() default 0;
	String onTimeoutStep() default "";
}

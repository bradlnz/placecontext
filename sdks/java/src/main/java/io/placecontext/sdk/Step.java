package io.placecontext.sdk;
import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
@Repeatable(Steps.class)
public @interface Step {
    int value() default 0;
    String key() default "";
    String nextStep() default "";
    String elseStep() default "";
    String when() default "";
	int delaySeconds() default 0;
	int responseTimeoutSeconds() default 0;
	String onTimeoutStep() default "";
}

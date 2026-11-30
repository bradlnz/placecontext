package io.placecontext.sdk;
import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
@Repeatable(Steps.class)
public @interface Step {
    int value();
    String when() default "";
}

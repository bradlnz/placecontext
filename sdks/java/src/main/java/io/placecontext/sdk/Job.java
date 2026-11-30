package io.placecontext.sdk;

import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
public @interface Job {
    String value();
    String name() default "";
    String description() default "";
}

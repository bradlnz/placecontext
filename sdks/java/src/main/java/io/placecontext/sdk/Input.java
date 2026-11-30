package io.placecontext.sdk;

import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.PARAMETER)
public @interface Input {
    String name() default "";
    String label() default "";
    String type() default "";
    String defaultJson() default "";
    boolean required() default true;
}

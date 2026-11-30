package io.placecontext.sdk;

import java.lang.annotation.*;

@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.METHOD)
public @interface HumanInTheLoop {
    String value();
    String instructions();
    String responseField();
    String responseType() default "text";
}

package io.placecontext.sdk;

import com.google.gson.Gson;
import com.google.gson.JsonObject;
import java.lang.reflect.GenericArrayType;
import java.lang.reflect.Modifier;
import java.lang.reflect.ParameterizedType;
import java.lang.reflect.Type;
import java.util.Arrays;

/** The complete effective input of the current job invocation. */
public final class PlaceContextEvent<T> {
	private final JsonObject input;
	private final Gson gson;
	private final Type payloadType;

	PlaceContextEvent(JsonObject input, Gson gson, Type payloadType) {
		this.input = input;
		this.gson = gson;
		this.payloadType = payloadType;
	}

	/** Binds the defaults overlaid with incoming values to the declared payload type. */
	public T data() {
		return gson.fromJson(input.deepCopy(), payloadType);
	}

	static Type payloadType(Type eventType) {
		if (eventType instanceof ParameterizedType event) {
			var payload = event.getActualTypeArguments()[0];
			if (isConcrete(payload)) return payload;
		}
		throw new IllegalArgumentException("PlaceContextEvent requires a concrete payload type, for example PlaceContextEvent<JsonObject>");
	}

	private static boolean isConcrete(Type type) {
		if (type instanceof Class<?> cls)
			return cls.isArray() ? isConcrete(cls.getComponentType()) : cls.getTypeParameters().length == 0;
		if (type instanceof ParameterizedType parameterized) {
			var owner = parameterized.getOwnerType();
			var staticType = parameterized.getRawType() instanceof Class<?> raw && Modifier.isStatic(raw.getModifiers());
			return (owner == null || staticType || isConcrete(owner))
				&& Arrays.stream(parameterized.getActualTypeArguments()).allMatch(PlaceContextEvent::isConcrete);
		}
		return type instanceof GenericArrayType array && isConcrete(array.getGenericComponentType());
	}
}

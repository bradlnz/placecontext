package io.placecontext.sdk;

import com.google.gson.JsonObject;

/** The complete effective input of the current job invocation. */
public interface FunctionInput {
	/** Returns an independent copy of the job defaults overlaid with incoming values. */
	JsonObject data();
}

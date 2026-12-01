package io.placecontext.sdk;

import java.io.IOException;

/** A saved-query HTTP failure, without any response body or transport details. */
public final class SdkDataQueryException extends IOException {
	private final int statusCode;

	SdkDataQueryException(int statusCode) {
		super("The saved query was unavailable for this SDK invocation.");
		this.statusCode = statusCode;
	}

	public int statusCode() {
		return statusCode;
	}
}

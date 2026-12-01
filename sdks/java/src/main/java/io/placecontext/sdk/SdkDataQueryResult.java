package io.placecontext.sdk;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/** Column names and nullable text cells returned by a saved query. */
public record SdkDataQueryResult(List<String> columns, List<List<String>> rows, boolean truncated) {
	public SdkDataQueryResult {
		columns = List.copyOf(columns);
		rows = rows.stream().map(row -> Collections.unmodifiableList(new ArrayList<>(row))).toList();
	}
}

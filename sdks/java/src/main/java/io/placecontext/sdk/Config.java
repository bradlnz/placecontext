package io.placecontext.sdk;
import java.net.URI;
import java.util.Set;
import java.util.UUID;

public record Config(String endpoint, UUID projectId, String apiKey) {
    public Config {
        URI base = URI.create(endpoint);
        if (!Set.of("http", "https").contains(base.getScheme()) || base.getHost() == null
            || base.getUserInfo() != null || base.getQuery() != null || base.getFragment() != null
            || projectId == null || projectId.equals(new UUID(0, 0)) || apiKey == null || apiKey.isBlank())
            throw new IllegalArgumentException("SDK configuration requires an HTTP(S) endpoint, project ID and API key");
    }
}

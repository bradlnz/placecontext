package io.placecontext.sdk;

import java.util.concurrent.CancellationException;
import java.util.concurrent.atomic.AtomicBoolean;

public final class CancellationToken {
    private final AtomicBoolean cancelled = new AtomicBoolean();
    public boolean isCancellationRequested() { return cancelled.get(); }
    public void throwIfCancellationRequested() {
        if (cancelled.get()) throw new CancellationException("SDK invocation cancelled");
    }
    void cancel() { cancelled.set(true); }
}

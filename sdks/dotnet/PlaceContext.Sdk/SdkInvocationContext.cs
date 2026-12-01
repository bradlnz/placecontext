namespace PlaceContext.Sdk;

public sealed record SdkDataQueryResult(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string?>> Rows, bool Truncated);

/// <summary>The scoped capabilities available while one connected SDK invocation is active.</summary>
public sealed class SdkInvocationContext
{
	private readonly Func<string, IReadOnlyDictionary<string, object?>?, CancellationToken, Task<SdkDataQueryResult>> _query;
	private readonly CancellationToken _invocationToken;
	private int _finished;

	internal SdkInvocationContext(
		Func<string, IReadOnlyDictionary<string, object?>?, CancellationToken, Task<SdkDataQueryResult>> query,
		CancellationToken invocationToken)
	{
		_query = query;
		_invocationToken = invocationToken;
	}

	/// <summary>Read a server-approved saved query from the invocation's own project. No SQL or credentials are accepted.</summary>
	public async Task<SdkDataQueryResult> QueryDataAsync(string name, IReadOnlyDictionary<string, object?>? parameters = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		if (Volatile.Read(ref _finished) != 0)
		{
			throw new InvalidOperationException("The SDK invocation is no longer active.");
		}
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(_invocationToken, cancellationToken);
		linked.Token.ThrowIfCancellationRequested();
		return await _query(name, parameters, linked.Token);
	}

	internal void Complete() => Interlocked.Exchange(ref _finished, 1);
}

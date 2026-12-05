namespace PlaceContext.Infrastructure.Security;

/// <summary>HTTP transport shared by the host and managed queue clients on the platform Service.</summary>
public static class InternalHttpTransport
{
	public const string RequiredKey = "PlaceContext:InternalHttpTls:Required";
	public const string QueueClientLabel = "placecontext.io/queue-client";

	private const string ServiceHost = "placecontext.placecontext.svc.cluster.local";

	internal static string QueueApiOrigin(bool required)
		=> (required ? "https://" : "http://") + ServiceHost;
}

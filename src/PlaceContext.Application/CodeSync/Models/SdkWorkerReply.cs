namespace PlaceContext.Application.CodeSync;
public sealed record SdkWorkerReply(bool Accepted, SdkInvocation? Work = null);

using System.Security.Cryptography;
using System.Text;

namespace PlaceContext.Application.CodeSync;

public sealed class SdkDataQueryOptions
{
	public const string SectionName = "PlaceContext:SdkData";
	public IReadOnlyList<SdkDataQueryGrant> Grants { get; set; } = [];
}

public sealed class SdkDataQueryGrant
{
	public Guid ProjectId { get; set; }
	public string Package { get; set; } = "";
	public string Function { get; set; } = "";
	public Guid SavedQueryId { get; set; }
	public string SqlSha256 { get; set; } = "";

	public static string Fingerprint(string sql) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
}

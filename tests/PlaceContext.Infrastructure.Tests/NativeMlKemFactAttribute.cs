using System.Security.Cryptography;

namespace PlaceContext.Infrastructure.Tests;

internal sealed class NativeMlKemFactAttribute : FactAttribute
{
	public NativeMlKemFactAttribute()
	{
		if (!MLKem.IsSupported)
			Skip = "The operating system does not expose native ML-KEM.";
	}
}

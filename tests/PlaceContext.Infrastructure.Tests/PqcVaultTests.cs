using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using PlaceContext.Infrastructure.Security;

namespace PlaceContext.Infrastructure.Tests;

public sealed class PqcVaultTests
{
	[Fact]
	public void Vault_keeps_existing_ciphertext_and_does_not_accept_a_pqc_envelope_without_its_key()
	{
		var provider = new EphemeralDataProtectionProvider();
		var data = new DataProtectionEncryptor(provider);
		using var protector = new DataProtectionSecretProtector(data);
		var existing = data.Protect("synthetic secret", PlaceContext.Application.Secrets.IDataEncryptor.Purpose.Vault);

		Assert.Equal("synthetic secret", protector.Unprotect(existing));
		Assert.StartsWith(DataProtectionEncryptor.Prefix, protector.Protect("synthetic secret"));
		Assert.Throws<CryptographicException>(() => protector.Unprotect(PqcVaultEnvelope.Prefix + "invalid"));
		Assert.Throws<InvalidOperationException>(() => new DataProtectionSecretProtector(data, null, writePqc: true));
	}

	[NativeMlKemFact]
	public void Hybrid_vault_requires_both_keys_and_rejects_modified_envelopes()
	{
		var provider = new EphemeralDataProtectionProvider();
		var data = new DataProtectionEncryptor(provider);
		using var old = new DataProtectionSecretProtector(data);
		var firstPath = Path.GetTempFileName();
		var wrongPath = Path.GetTempFileName();
		try
		{
			SaveTestKey(firstPath);
			SaveTestKey(wrongPath);
			using var writer = Open(data, provider, firstPath, true);
			using var reader = Open(data, provider, firstPath, false);
			using var wrongKem = Open(data, provider, wrongPath, false);
			var differentDp = new EphemeralDataProtectionProvider();
			using var wrongDp = Open(new DataProtectionEncryptor(differentDp), differentDp, firstPath, false);
			const string secret = "synthetic vault test 🧪";
			var protectedValue = writer.Protect(secret);

			Assert.StartsWith(PqcVaultEnvelope.Prefix, protectedValue);
			Assert.NotEqual(protectedValue, writer.Protect(secret));
			Assert.Equal(secret, reader.Unprotect(protectedValue));
			Assert.Equal(secret, writer.Unprotect(old.Protect(secret)));
			Assert.StartsWith(DataProtectionEncryptor.Prefix, reader.Protect(secret));
			Assert.ThrowsAny<CryptographicException>(() => wrongKem.Unprotect(protectedValue));
			Assert.ThrowsAny<CryptographicException>(() => wrongDp.Unprotect(protectedValue));

			var payload = Convert.FromBase64String(protectedValue[PqcVaultEnvelope.Prefix.Length..]);
			foreach (var offset in new[] { 0, MLKemAlgorithm.MLKem768.CiphertextSizeInBytes, payload.Length - 1 })
			{
				var altered = payload.ToArray();
				altered[offset] ^= 1;
				Assert.ThrowsAny<CryptographicException>(() => reader.Unprotect(PqcVaultEnvelope.Prefix + Convert.ToBase64String(altered)));
			}
			Assert.Throws<CryptographicException>(() => reader.Unprotect(PqcVaultEnvelope.Prefix + "eA=="));
			Assert.Throws<CryptographicException>(() => reader.Unprotect(protectedValue[1..]));
			Assert.Throws<CryptographicException>(() => writer.Protect(new string('x', 64 * 1024 + 1)));
		}
		finally
		{
			File.Delete(firstPath);
			File.Delete(wrongPath);
		}
	}

	private static DataProtectionSecretProtector Open(DataProtectionEncryptor data, IDataProtectionProvider provider, string path, bool write)
		=> new(data, new PqcVaultEnvelope(path, provider), write);

	private static void SaveTestKey(string path)
	{
		var bytes = RandomNumberGenerator.GetBytes(MLKemAlgorithm.MLKem768.PrivateSeedSizeInBytes);
		try { File.WriteAllBytes(path, bytes); }
		finally { CryptographicOperations.ZeroMemory(bytes); }
	}
}

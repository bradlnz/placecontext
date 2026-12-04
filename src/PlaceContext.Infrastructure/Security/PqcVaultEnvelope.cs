using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace PlaceContext.Infrastructure.Security;

/// <summary>ML-KEM-768 and AES-256-GCM around a separately purpose-bound Data Protection payload.</summary>
internal sealed class PqcVaultEnvelope : IDisposable
{
	internal const string Prefix = "pcvault2.";
	private const int NonceSize = 12;
	private const int TagSize = 16;
	private const int MaxSecretChars = 64 * 1024;
	private const int MaxEnvelopeChars = 512 * 1024;
	private static readonly MLKemAlgorithm Algorithm = MLKemAlgorithm.MLKem768;

	private readonly MLKem _recipient;
	private readonly IDataProtector _inner;
	private readonly object _keyLock = new();

	internal PqcVaultEnvelope(string keyPath, IDataProtectionProvider provider)
	{
		if (!MLKem.IsSupported)
			throw new PlatformNotSupportedException("Vault PQC requires native ML-KEM support (OpenSSL 3.5+ on Linux).");
		if (!Path.IsPathFullyQualified(keyPath))
			throw new InvalidOperationException("Vault PQC requires an absolute private seed path.");

		using var file = File.OpenRead(keyPath);
		if (file.Length != Algorithm.PrivateSeedSizeInBytes)
			throw new CryptographicException("Invalid vault ML-KEM-768 seed size.");
		Span<byte> seed = stackalloc byte[Algorithm.PrivateSeedSizeInBytes];
		try
		{
			file.ReadExactly(seed);
			_recipient = MLKem.ImportPrivateSeed(Algorithm, seed);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(seed);
		}
		_inner = provider.CreateProtector("placecontext.vault.pqc.inner.v2");
	}

	internal string Protect(string value)
	{
		if (value.Length > MaxSecretChars)
			throw new CryptographicException("Vault secret exceeds the PQC envelope size limit.");

		var inner = System.Text.Encoding.UTF8.GetBytes(_inner.Protect(value));
		var payload = new byte[Algorithm.CiphertextSizeInBytes + NonceSize + TagSize + inner.Length];
		var kem = payload.AsSpan(0, Algorithm.CiphertextSizeInBytes);
		var nonce = payload.AsSpan(kem.Length, NonceSize);
		var tag = payload.AsSpan(kem.Length + NonceSize, TagSize);
		var ciphertext = payload.AsSpan(kem.Length + NonceSize + TagSize);
		Span<byte> shared = stackalloc byte[32];
		Span<byte> key = stackalloc byte[32];
		try
		{
			lock (_keyLock)
				_recipient.Encapsulate(kem, shared);
			DeriveKey(shared, kem, key);
			RandomNumberGenerator.Fill(nonce);
			using var aes = new AesGcm(key, TagSize);
			aes.Encrypt(nonce, inner, ciphertext, tag, kem);
			return Prefix + Convert.ToBase64String(payload);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(shared);
			CryptographicOperations.ZeroMemory(key);
		}
	}

	internal string Unprotect(string envelope)
	{
		if (!envelope.StartsWith(Prefix, StringComparison.Ordinal) || envelope.Length > MaxEnvelopeChars)
			throw new CryptographicException("Invalid vault PQC envelope.");

		byte[] payload;
		try { payload = Convert.FromBase64String(envelope[Prefix.Length..]); }
		catch (FormatException e) { throw new CryptographicException("Invalid vault PQC envelope.", e); }
		var overhead = Algorithm.CiphertextSizeInBytes + NonceSize + TagSize;
		if (payload.Length <= overhead)
			throw new CryptographicException("Invalid vault PQC envelope.");

		var kem = payload.AsSpan(0, Algorithm.CiphertextSizeInBytes);
		var nonce = payload.AsSpan(kem.Length, NonceSize);
		var tag = payload.AsSpan(kem.Length + NonceSize, TagSize);
		var inner = new byte[payload.Length - overhead];
		Span<byte> shared = stackalloc byte[32];
		Span<byte> key = stackalloc byte[32];
		try
		{
			lock (_keyLock)
				_recipient.Decapsulate(kem, shared);
			DeriveKey(shared, kem, key);
			using var aes = new AesGcm(key, TagSize);
			aes.Decrypt(nonce, payload.AsSpan(overhead), tag, inner, kem);
			return _inner.Unprotect(System.Text.Encoding.UTF8.GetString(inner));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(shared);
			CryptographicOperations.ZeroMemory(key);
			CryptographicOperations.ZeroMemory(inner);
		}
	}

	private static void DeriveKey(ReadOnlySpan<byte> shared, ReadOnlySpan<byte> kem, Span<byte> key)
		=> HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, key, salt: kem, info: "placecontext.vault.pqc.aes256gcm.v2"u8);

	public void Dispose()
	{
		lock (_keyLock)
			_recipient.Dispose();
	}
}

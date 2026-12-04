using System.Security.Cryptography;
using PlaceContext.Application.Secrets;

namespace PlaceContext.Infrastructure.Security;

/// <summary>Reads existing vault records and optionally writes a hybrid post-quantum envelope.</summary>
public sealed class DataProtectionSecretProtector : ISecretProtector, IDisposable
{
	private readonly IDataEncryptor _enc;
	private readonly PqcVaultEnvelope? _pqc;
	private readonly bool _writePqc;

	public DataProtectionSecretProtector(IDataEncryptor enc) : this(enc, null, false) { }

	internal DataProtectionSecretProtector(IDataEncryptor enc, PqcVaultEnvelope? pqc, bool writePqc)
	{
		if (writePqc && pqc is null)
			throw new InvalidOperationException("Vault PQC writes require a configured ML-KEM-768 private key.");
		_enc = enc;
		_pqc = pqc;
		_writePqc = writePqc;
	}

	public string Protect(string plaintext)
		=> _writePqc ? _pqc!.Protect(plaintext) : _enc.Protect(plaintext, IDataEncryptor.Purpose.Vault);

	public string Unprotect(string ciphertext)
	{
		if (!ciphertext.StartsWith(PqcVaultEnvelope.Prefix, StringComparison.Ordinal))
		{
			if (_pqc is not null && ciphertext.Length != 0 && !_enc.IsProtected(ciphertext))
				throw new CryptographicException("Unrecognized vault ciphertext format.");
			return _enc.Unprotect(ciphertext, IDataEncryptor.Purpose.Vault);
		}

		return (_pqc ?? throw new CryptographicException("Vault PQC private key is not configured."))
			.Unprotect(ciphertext);
	}

	public void Dispose() => _pqc?.Dispose();
}

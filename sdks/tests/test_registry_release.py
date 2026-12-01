import hashlib
import importlib.util
import io
from pathlib import Path
import shutil
import subprocess
import tarfile
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

spec = importlib.util.spec_from_file_location(
	"registry_release", Path(__file__).resolve().parents[1] / "registry-release.py")
release = importlib.util.module_from_spec(spec)
spec.loader.exec_module(release)


def checksums(root, paths):
	(root / "SHA256SUMS").write_text("".join(
		f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.relative_to(root).as_posix()}\n"
		for path in sorted(paths)
	))


def java_fixture(root):
	subdir = root / "io/placecontext/placecontext-sdk/0.3.0"
	subdir.mkdir(parents=True)
	paths = [subdir / f"placecontext-sdk-0.3.0{suffix}" for suffix in
		(".jar", "-sources.jar", "-javadoc.jar", ".pom")]
	for path in paths[:-1]:
		path.write_bytes(b"test jar bytes")
	paths[-1].write_text('<project xmlns="http://maven.apache.org/POM/4.0.0">'
		'<groupId>io.placecontext</groupId><artifactId>placecontext-sdk</artifactId>'
		'<version>0.3.0</version></project>')
	checksums(root, paths)
	return paths


class RegistryReleaseTests(unittest.TestCase):
	def test_npm_candidate_rejects_wrong_coordinates_and_changed_bytes(self):
		with TemporaryDirectory() as temp:
			root = Path(temp)
			path = root / "placecontext-sdk-0.3.0.tgz"
			for name, accepted in (("@placecontext/sdk", True), ("@other/sdk", False)):
				body = f'{{"name":"{name}","version":"0.3.0"}}'.encode()
				with tarfile.open(path, "w:gz") as archive:
					member = tarfile.TarInfo("package/package.json")
					member.size = len(body)
					archive.addfile(member, io.BytesIO(body))
				checksums(root, [path])
				if accepted:
					self.assertEqual(release.verify(root, "node", "0.3.0"), [path])
				else:
					with self.assertRaisesRegex(ValueError, "npm package coordinates"):
						release.verify(root, "node", "0.3.0")
			path.write_bytes(b"tampered")
			with self.assertRaisesRegex(ValueError, "checksum manifest"):
				release.verify(root, "node", "0.3.0")
			with self.assertRaisesRegex(ValueError, "stable"):
				release.verify(root, "node", "../0.3.0")

	def test_java_candidate_rejects_changed_coordinates_with_valid_checksums(self):
		with TemporaryDirectory() as temp:
			root = Path(temp)
			paths = java_fixture(root)
			self.assertEqual(release.verify(root, "java", "0.3.0"), paths)
			paths[-1].write_text(paths[-1].read_text().replace("io.placecontext", "io.other"))
			checksums(root, paths)
			with self.assertRaisesRegex(ValueError, "Maven coordinates"):
				release.verify(root, "java", "0.3.0")

	@unittest.skipUnless(shutil.which("gpg"), "GPG is required for signature verification")
	def test_central_bundle_has_expected_files_signatures_and_digests(self):
		with TemporaryDirectory() as temp, TemporaryDirectory() as keyring:
			root = Path(temp)
			paths = java_fixture(root)
			verified = release.verify(root, "java", "0.3.0")
			gpg = ["gpg", "--no-options", "--homedir", keyring, "--batch", "--no-tty"]
			subprocess.run([*gpg, "--pinentry-mode", "loopback", "--passphrase", "",
				"--quick-generate-key", "SDK test <sdk@example.invalid>", "ed25519", "sign", "1d"],
				check=True, capture_output=True)
			keys = subprocess.check_output([*gpg, "--with-colons", "--list-keys"], text=True)
			fingerprint = next(line.split(":")[9] for line in keys.splitlines() if line.startswith("fpr:"))
			subprocess.run([*gpg, "--pinentry-mode", "loopback", "--passphrase", "",
				"--quick-add-key", fingerprint, "ed25519", "sign", "1d"], check=True, capture_output=True)
			keys = subprocess.check_output([*gpg, "--with-colons", "--list-keys"], text=True)
			primary, subkey = [line.split(":")[9] for line in keys.splitlines() if line.startswith("fpr:")]
			self.assertEqual(primary, fingerprint)
			key = subprocess.check_output([*gpg, "--armor", "--export-secret-keys", fingerprint], text=True)
			bundle = root / "central.zip"
			with self.assertRaisesRegex(ValueError, "signing-capable primary"):
				release.sign_bundle(root, verified, bundle, key, "", subkey)
			self.assertFalse(bundle.exists())
			release.sign_bundle(root, verified, bundle, key, "", fingerprint)
			with ZipFile(bundle) as archive:
				self.assertEqual(len(archive.namelist()), 24)
				for path in paths:
					name = path.relative_to(root).as_posix()
					data = archive.read(name)
					self.assertEqual(data, path.read_bytes())
					for digest in ("md5", "sha1", "sha256", "sha512"):
						self.assertEqual(archive.read(f"{name}.{digest}").decode(),
							hashlib.new(digest, data, usedforsecurity=False).hexdigest())
					signature = root / "signature.asc"
					signature.write_bytes(archive.read(f"{name}.asc"))
					status = subprocess.check_output([*gpg, "--status-fd", "1", "--verify", str(signature), str(path)],
						text=True, stderr=subprocess.DEVNULL)
					signer, = [line.split()[2] for line in status.splitlines() if line.startswith("[GNUPG:] VALIDSIG ")]
					self.assertEqual(signer, fingerprint)


if __name__ == "__main__":
	unittest.main()

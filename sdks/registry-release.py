"""Validate staged SDK artifacts before using registry or signing credentials."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tarfile
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET
from zipfile import ZIP_DEFLATED, ZipFile


VERSION = re.compile(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)")
FINGERPRINT = re.compile(r"[0-9A-Fa-f]{40}|[0-9A-Fa-f]{64}")
POM = {"m": "http://maven.apache.org/POM/4.0.0"}


def verify(root, sdk, version):
	if not VERSION.fullmatch(version):
		raise ValueError("Expected stable MAJOR.MINOR.PATCH")
	if sdk == "node":
		names = [f"placecontext-sdk-{version}.tgz"]
	else:
		prefix = f"io/placecontext/placecontext-sdk/{version}/placecontext-sdk-{version}"
		names = [prefix + suffix for suffix in (".jar", "-sources.jar", "-javadoc.jar", ".pom")]
	paths = [root / name for name in names]
	expected = "".join(
		f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.relative_to(root).as_posix()}\n"
		for path in sorted(paths)
	)
	if (root / "SHA256SUMS").read_text() != expected:
		raise ValueError("Candidate checksum manifest does not match the expected artifacts")
	if sdk == "node":
		with tarfile.open(paths[0], "r:gz") as archive:
			member, = (item for item in archive if item.name == "package/package.json" and item.isfile())
			with archive.extractfile(member) as handle:
				package = json.load(handle)
		if (package.get("name"), package.get("version")) != ("@placecontext/sdk", version):
			raise ValueError("Unexpected npm package coordinates")
	else:
		pom = ET.parse(paths[-1])
		coordinates = [pom.findtext(f"m:{key}", namespaces=POM) for key in ("groupId", "artifactId", "version")]
		if coordinates != ["io.placecontext", "placecontext-sdk", version]:
			raise ValueError("Unexpected Maven coordinates")
	return paths


def require_signing_primary(gpg, fingerprint):
	keys = subprocess.run([*gpg, "--with-colons", "--list-secret-keys", "--fingerprint"],
		check=True, capture_output=True, text=True).stdout
	signing_primary = False
	for line in keys.splitlines():
		fields = line.split(":")
		if fields[0] in {"sec", "ssb"}:
			signing_primary = fields[0] == "sec" and "s" in fields[11] and fields[1] not in {"d", "e", "i", "r"}
		elif fields[0] == "fpr":
			if signing_primary and fields[9] == fingerprint.upper():
				return
			signing_primary = False
	raise ValueError("Expected the fingerprint of a usable signing-capable primary key")


def sign_bundle(root, paths, bundle, key, passphrase, fingerprint):
	if not key or not FINGERPRINT.fullmatch(fingerprint):
		raise ValueError("Expected the configured project signing key and full fingerprint")
	with TemporaryDirectory(prefix="placecontext-maven-") as temp:
		gpg = ["gpg", "--no-options", "--homedir", temp, "--batch", "--no-tty"]
		subprocess.run([*gpg, "--import"], input=key.encode(), check=True, capture_output=True)
		require_signing_primary(gpg, fingerprint)
		with ZipFile(bundle, "x", ZIP_DEFLATED) as archive:
			for path in paths:
				relative = path.relative_to(root).as_posix()
				data = path.read_bytes()
				archive.writestr(relative, data)
				for algorithm in ("md5", "sha1", "sha256", "sha512"):
					# Central requires the MD5 and SHA-1 files for distribution compatibility.
					digest = hashlib.new(algorithm, data, usedforsecurity=False).hexdigest()
					archive.writestr(f"{relative}.{algorithm}", digest)
				signed = subprocess.run(
					[*gpg, "--pinentry-mode", "loopback", "--passphrase-fd", "0",
					 "--local-user", f"{fingerprint}!", "--armor", "--detach-sign", "--output", "-", str(path)],
					input=(passphrase + "\n").encode(), check=True, capture_output=True,
				).stdout
				archive.writestr(f"{relative}.asc", signed)


def main():
	parser = argparse.ArgumentParser(description=__doc__)
	parser.add_argument("sdk", choices=("node", "java"))
	parser.add_argument("version")
	parser.add_argument("candidate", type=Path)
	parser.add_argument("--bundle", type=Path)
	args = parser.parse_args()
	try:
		paths = verify(args.candidate, args.sdk, args.version)
		if args.bundle:
			if args.sdk != "java":
				parser.error("Only Java needs a signed bundle")
			sign_bundle(args.candidate, paths, args.bundle, os.environ.get("MAVEN_SIGNING_KEY", ""),
				os.environ.get("MAVEN_SIGNING_PASSPHRASE", ""), os.environ.get("MAVEN_SIGNING_FINGERPRINT", ""))
	except subprocess.CalledProcessError:
		parser.exit(1, "GPG could not import or sign with the configured project key. No upload.\n")
	except (OSError, ValueError, ET.ParseError, tarfile.TarError) as error:
		parser.exit(1, f"Registry candidate verification failed: {error}\n")


if __name__ == "__main__":
	main()

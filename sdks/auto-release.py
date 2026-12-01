"""Plan immutable SDK tags and dispatch existing protected release workflows."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tomllib
import xml.etree.ElementTree as ET


REPOSITORY = "bradlnz/placecontext"
SUPPORTED = {
	"dotnet": ("sdks/dotnet/PlaceContext.Sdk/PlaceContext.Sdk.csproj", "sdk-nuget-publish.yml"),
	"python": ("sdks/python/pyproject.toml", "sdk-pypi-publish.yml"),
	"ruby": ("sdks/ruby/placecontext.gemspec", "sdk-rubygems-publish.yml"),
	"rust": ("sdks/rust/Cargo.toml", "sdk-rust-publish.yml"),
}
BOOTSTRAP_COMMIT = "2edc0f60977be97a5e4d19b1abee6b720621bb1c"
PYTHON_RECOVERY_REF = "sdk-python-v0.2.0-recovery1"
VERSION = re.compile(r"(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)")
COMMIT = re.compile(r"[0-9a-f]{40}")
MAIN = "refs/remotes/origin/main"
RUST_INITIAL_VERSION = "0.1.0"


def run(*args):
	return subprocess.run(args, check=True, text=True, capture_output=True).stdout


def manifest_version(sdk, content):
	expected_name = "placecontext"
	if sdk == "rust":
		package = tomllib.loads(content)["package"]
		name, version = package["name"], package["version"]
		expected_name = "placecontext-sdk"
	elif sdk == "python":
		project = tomllib.loads(content)["project"]
		name, version = project["name"], project["version"]
	elif sdk == "dotnet":
		project = ET.fromstring(content)
		ids, versions = (project.findall(f"./PropertyGroup/{field}") for field in ("PackageId", "Version"))
		if len(ids) != 1 or len(versions) != 1 or ids[0].text != "PlaceContext.Sdk":
			raise ValueError("Expected exactly one PlaceContext.Sdk PackageId and Version")
		name, version = "placecontext", versions[0].text
	else:
		def literal(field):
			matches = re.findall(
				rf'''(?m)^\s*spec\.{field}\s*=\s*(['"])([^'"\n]+)\1\s*$''', content)
			if len(matches) != 1:
				raise ValueError(f"Expected exactly one literal gemspec {field}")
			return matches[0][1]
		name, version = literal("name"), literal("version")
	if name != expected_name or not isinstance(version, str) or not VERSION.fullmatch(version):
		raise ValueError(f"Invalid stable {sdk} SDK package name or version")
	return version


def require_main_commit(sha):
	if not COMMIT.fullmatch(sha):
		raise ValueError("Expected a complete lowercase commit SHA")
	run("git", "merge-base", "--is-ancestor", sha, MAIN)


def release(sdk, version, sha):
	if not VERSION.fullmatch(version) or not COMMIT.fullmatch(sha):
		raise ValueError("Invalid release version or commit")
	_, workflow = SUPPORTED[sdk]
	return {"sdk": sdk, "tag": f"sdk-{sdk}-v{version}", "sha": sha, "workflow": workflow}


def python_recovery(sha):
	if not COMMIT.fullmatch(sha):
		raise ValueError("Invalid recovery workflow commit")
	return {"sdk": "python", "tag": PYTHON_RECOVERY_REF, "sha": sha, "workflow": SUPPORTED["python"][1]}


def read_version(sdk, sha):
	manifest, _ = SUPPORTED[sdk]
	return manifest_version(sdk, run("git", "show", f"{sha}:{manifest}"))


def plan(event, head):
	require_main_commit(head)
	if os.environ["GITHUB_EVENT_NAME"] == "workflow_dispatch":
		inputs = event["inputs"]
		sdk, version, sha = inputs["sdk"], inputs["version"], inputs.get("commit", "")
		if sdk == "python-recovery":
			if version != "0.2.0" or sha:
				raise ValueError("Python recovery only accepts version 0.2.0 with no commit override")
			original = run("git", "rev-parse", "--verify", "refs/tags/sdk-python-v0.2.0^{commit}").strip()
			if original != BOOTSTRAP_COMMIT or read_version("python", original) != version:
				raise ValueError("Recovery requires the unchanged original Python 0.2.0 tag")
			run("git", "merge-base", "--is-ancestor", original, head)
			return [python_recovery(head)]
		if sdk == "rust-bootstrap":
			if version != RUST_INITIAL_VERSION or sha or read_version("rust", head) != version:
				raise ValueError("Rust bootstrap requires the initial version at this main commit with no commit override")
			return [release("rust", version, head)]
		if sdk == "rust" and version == RUST_INITIAL_VERSION:
			raise ValueError("Use the explicit rust-bootstrap mode for the initial crate")
		if sdk != "rust" and version == "0.2.0":
			if sdk == "dotnet":
				raise ValueError(".NET SDK 0.2.0 is already public and cannot be bootstrapped")
			if sha and sha != BOOTSTRAP_COMMIT:
				raise ValueError("SDK 0.2.0 must use the immutable initial release commit")
			sha = BOOTSTRAP_COMMIT
		require_main_commit(sha)
		if read_version(sdk, sha) != version:
			raise ValueError("Requested release version does not match the manifest")
		planned = [release(sdk, version, sha)]
	else:
		before = event["before"]
		if not COMMIT.fullmatch(before) or before == "0" * 40:
			raise ValueError("No previous main commit; use explicit reviewed release dispatch")
		planned = []
		for sdk in SUPPORTED:
			old, new = (read_version(sdk, sha) for sha in (before, head))
			if new == old:
				continue
			if tuple(map(int, new.split("."))) <= tuple(map(int, old.split("."))):
				raise ValueError(f"SDK {sdk} version must increase")
			planned.append(release(sdk, new, head))
	return planned


def tag_target(tag):
	path = f"repos/{REPOSITORY}/git/ref/tags/{tag}"
	try:
		ref = json.loads(run("gh", "api", "--method", "GET", path))
	except subprocess.CalledProcessError as error:
		if "(HTTP 404)" in error.stderr:
			return None
		raise
	if ref["object"]["type"] != "commit":
		raise ValueError(f"Expected a lightweight commit tag for {tag}")
	return ref["object"]["sha"]


def ensure_tag(tag, sha, manual):
	target = tag_target(tag)
	if target is not None:
		if target != sha:
			raise ValueError(f"{tag} already points to a different commit; no refs changed")
		return manual
	try:
		run("gh", "api", "--method", "POST", f"repos/{REPOSITORY}/git/refs",
			"-f", f"ref=refs/tags/{tag}", "-f", f"sha={sha}")
	except subprocess.CalledProcessError as error:
		if "(HTTP 422)" not in (error.stderr or ""):
			raise
		target = tag_target(tag)
		if target is None:
			raise
		if target != sha:
			raise ValueError(f"{tag} was created concurrently for a different commit; no refs changed") from error
		return manual
	if tag_target(tag) != sha:
		raise ValueError(f"Could not verify the new tag {tag}")
	return True


def dispatch(tag, sha, workflow):
	if tag_target(tag) != sha:
		raise ValueError(f"Ref {tag} is not at the reviewed commit")
	inputs = ["-F", "inputs[publish]=true"]
	if workflow == SUPPORTED["rust"][1] and tag == f"sdk-rust-v{RUST_INITIAL_VERSION}":
		inputs.extend(["-F", "inputs[bootstrap]=true"])
	run("gh", "api", "--method", "POST", f"repos/{REPOSITORY}/actions/workflows/{workflow}/dispatches",
		"-f", f"ref={tag}", *inputs)


def set_output(name, value):
	with Path(os.environ["GITHUB_OUTPUT"]).open("a") as handle:
		handle.write(f"{name}={json.dumps(value, separators=(',', ':'))}\n")


def execute(mode, items, manual):
	if mode not in {"tag", "dispatch"}:
		raise ValueError("Unknown SDK release action")
	failures = []
	verified = []
	for item in items:
		sdk, tag, sha = (item[key] for key in ("sdk", "tag", "sha"))
		version = tag.removeprefix(f"sdk-{sdk}-v")
		if tag == PYTHON_RECOVERY_REF:
			if not manual or item != python_recovery(os.environ["GITHUB_SHA"]):
				raise ValueError("Python recovery requires a manual run on the selected main commit")
		elif item != release(sdk, version, sha):
			raise ValueError("Unexpected SDK release data")
		try:
			require_main_commit(sha)
			if not manual and read_version(sdk, MAIN) != version:
				print(f"Skipping {tag}: a newer version is already on main")
				continue
			if mode == "tag":
				if ensure_tag(tag, sha, manual):
					verified.append(item)
			else:
				dispatch(tag, sha, item["workflow"])
		except subprocess.CalledProcessError as error:
			sys.stderr.write(error.stderr or "")
			failures.append(tag)
		except ValueError as error:
			sys.stderr.write(f"{error}\n")
			failures.append(tag)
	if mode == "tag":
		set_output("releases", verified)
	if failures:
		raise ValueError(f"{mode} failed for {', '.join(failures)}; check Actions before manual recovery")


def main():
	if os.environ["GITHUB_REPOSITORY"] != REPOSITORY or os.environ["GITHUB_REF"] != "refs/heads/main":
		raise ValueError("Automatic SDK releases must originate from the canonical main branch")
	mode = sys.argv[1]
	event_name = os.environ["GITHUB_EVENT_NAME"]
	if event_name not in {"push", "workflow_dispatch"}:
		raise ValueError("Unsupported release event")
	if mode == "plan":
		event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
		set_output("releases", plan(event, os.environ["GITHUB_SHA"]))
		return
	execute(mode, json.loads(os.environ["RELEASES"]), event_name == "workflow_dispatch")


if __name__ == "__main__":
	try:
		main()
	except subprocess.CalledProcessError as error:
		sys.stderr.write(error.stderr or "")
		raise

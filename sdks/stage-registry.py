"""Build and smoke-test one unsigned SDK candidate without publishing."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parent
MAVEN_XML = {"m": "http://maven.apache.org/POM/4.0.0"}
STABLE_VERSION = r"(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)"


def run(*args, cwd=ROOT):
	try:
		return subprocess.check_output(args, cwd=cwd, text=True)
	except subprocess.CalledProcessError as error:
		sys.stderr.write(error.stdout)
		raise


def package_version(sdk):
	if sdk == "node":
		metadata = json.loads((ROOT / "node/package.json").read_text())
		if metadata.get("name") != "@placecontext/sdk":
			raise ValueError("Unexpected npm package name")
		return metadata["version"]
	metadata = ET.parse(ROOT / "java/pom.xml")
	maven_fields = [metadata.findtext(f"m:{field}", namespaces=MAVEN_XML)
		for field in ("groupId", "artifactId", "version")]
	if maven_fields[:2] != ["io.placecontext", "placecontext-sdk"]:
		raise ValueError("Unexpected Maven coordinates")
	return maven_fields[2]


def stage_node(output, consumer, version):
	tarball = output / f"placecontext-sdk-{version}.tgz"
	run("npm", "pack", "--pack-destination", str(output), cwd=ROOT / "node")
	run("npm", "install", "--no-audit", "--no-fund", "--ignore-scripts",
		"--no-package-lock", str(tarball), cwd=consumer)
	example = (ROOT / "examples/orders.mjs").read_text()
	(consumer / "orders.mjs").write_text(example.replace("'../node/index.mjs'", "'@placecontext/sdk'"))
	shutil.copyfile(ROOT / "node/test/agent-profiles.test.mjs", consumer / "agent-profiles.test.mjs")
	shutil.copyfile(ROOT / "node/test/tenant-data.test.mjs", consumer / "tenant-data.test.mjs")
	shutil.copyfile(ROOT / "node/test/function-input.test.mjs", consumer / "function-input.test.mjs")
	shutil.copyfile(ROOT / "node/test/agent-step-mcp.test.mjs", consumer / "agent-step-mcp.test.mjs")
	sub_workflow_test = (ROOT / "node/test/sub-workflow.test.mjs").read_text()
	(consumer / "sub-workflow.test.mjs").write_text(sub_workflow_test.replace("'../index.mjs'", "'@placecontext/sdk'"))
	run("node", "--test", "agent-profiles.test.mjs", "tenant-data.test.mjs", "function-input.test.mjs",
		"agent-step-mcp.test.mjs", "sub-workflow.test.mjs", cwd=consumer)
	run("node", "--input-type=module", "-e", """
import assert from 'node:assert/strict';
import { app } from './orders.mjs';
const manifest = app.manifest();
const flow = manifest.workflows.find(flow => flow.key === 'order');
assert.equal(manifest.version, 2);
const complete = flow.steps.find(step => step.key === 'complete');
assert.equal(complete.nextStep, '$end');
assert.equal(complete.elseStep, 'decline');
assert.deepEqual(await app.invoke('prepare', { customer: 'Ada', quantity: 2 }),
	{ customer: 'Ada', quantity: 2 });
""", cwd=consumer)


def stage_java(output, consumer, version):
	source = ROOT / "java"
	repository = Path(os.environ.get("PLACECONTEXT_MAVEN_REPOSITORY", consumer / "maven")).resolve()
	settings = os.environ.get("PLACECONTEXT_MAVEN_SETTINGS")
	maven = ["mvn", "--batch-mode", "-ntp", "--strict-checksums", f"-Dmaven.repo.local={repository}"]
	if settings:
		maven.extend(("--settings", str(Path(settings).resolve(strict=True))))
	shutil.rmtree(source / "target", ignore_errors=True)
	run(*maven, "verify", cwd=source)
	group = Path("io/placecontext/placecontext-sdk") / version
	artifacts = output / group
	artifacts.mkdir(parents=True)
	prefix = f"placecontext-sdk-{version}"
	for suffix in (".jar", "-sources.jar", "-javadoc.jar", ".pom"):
		name = prefix + suffix
		source_file = source / ("pom.xml" if suffix == ".pom" else f"target/{name}")
		shutil.copyfile(source_file, artifacts / name)
		if suffix == ".jar":
			binary = artifacts / name
	for path in (ROOT / "examples/java").glob("*.java"):
		shutil.copyfile(path, consumer / path.name)
	gson_version = ET.parse(source / "pom.xml").findtext(
		"m:dependencies/m:dependency[m:artifactId='gson']/m:version", namespaces=MAVEN_XML)
	if not gson_version or not re.fullmatch(STABLE_VERSION, gson_version):
		raise ValueError("Expected a fixed Gson version in the Java SDK POM")
	gson = repository / "com/google/code/gson/gson" / gson_version / f"gson-{gson_version}.jar"
	classpath = f"{binary}:{gson}"
	run("javac", "--release", "17", "-parameters", "-classpath", classpath,
		"Orders.java", "CancellationExample.java", cwd=consumer)
	manifest = json.loads(run("java", "-classpath", f".:{classpath}", "Orders", "manifest", cwd=consumer))
	assert manifest["version"] == 2 and manifest["package"] == "orders-java"
	workflow = next(flow for flow in manifest["workflows"] if flow["key"] == "order")
	complete = next(step for step in workflow["steps"] if step["key"] == "complete")
	assert (complete["nextStep"], complete["elseStep"]) == ("$end", "decline")
	cancellation = next(flow for flow in manifest["workflows"] if flow["key"] == "cancellation")
	assert [(step["key"], step["nextStep"]) for step in cancellation["steps"]] == [("wait", "$end")]
	contracts = ("AgentProfilesContract", "SdkDataContract", "WorkflowQueuesContract", "McpBindingContract", "NestedWorkflowsContract")
	for name in contracts:
		file = f"{name}.java"
		shutil.copyfile(source / "src/test/java/io/placecontext/sdk" / file, consumer / file)
		run("javac", "--release", "17", "-parameters", "-classpath", classpath,
			"-d", ".", file, cwd=consumer)
		run("java", "-classpath", f".:{classpath}", f"io.placecontext.sdk.{name}", cwd=consumer)



def main(sdk, destination, release_tag=""):
	if sdk not in {"node", "java"}:
		raise ValueError("Expected node or java")
	version = package_version(sdk)
	if not re.fullmatch(STABLE_VERSION, version, re.ASCII):
		raise ValueError("Expected a stable MAJOR.MINOR.PATCH version")
	if release_tag and release_tag != f"sdk-{sdk}-v{version}":
		raise ValueError(f"Expected release tag sdk-{sdk}-v{version}")
	if release_tag:
		run("git", "merge-base", "--is-ancestor", "HEAD", "refs/remotes/origin/main")
	output = Path(destination).resolve()
	output.mkdir(parents=True)
	with TemporaryDirectory() as tmp:
		stage = stage_node if sdk == "node" else stage_java
		stage(output, Path(tmp), version)
	files = sorted(p for p in output.rglob("*") if p.is_file())
	(output / "SHA256SUMS").write_text("".join(
		f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.relative_to(output)}\n"
		for path in files))
	print(f"Staged {sdk} SDK {version}. Nothing was published.")


if __name__ == "__main__":
	main(*sys.argv[1:])

import json
import os
import platform
from pathlib import Path
import subprocess
import tempfile
from threading import Thread
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import yaml


PROJECT = "70000000-0000-0000-0000-000000000001"
JOB = "70000000-0000-0000-0000-000000000002"
FLOW = "70000000-0000-0000-0000-000000000003"
KEY = "local-test-only"
MANIFEST = """version: 3
package: feasibility
jobs:
  - key: collect
    name: Collect evidence
    parameters: []
    defaults: {}
workflows:
  - key: feasibility
    name: Feasibility check
    steps:
      - type: job
        job: collect
        key: collect
        delaySeconds: 3
        nextStep: $end
"""


class Handler(BaseHTTPRequestHandler):
	def handle_request(self):
		size = int(self.headers.get("Content-Length", 0))
		body = json.loads(self.rfile.read(size)) if size else None
		self.server.requests.append((self.command, self.path, self.headers.get("X-Api-Key"), body))
		if self.command == "POST":
			status, payload = self.server.post_result
		elif self.path == "/healthz":
			status, payload = 200, "ok"
		else:
			status, payload = self.server.get_result
		response = json.dumps(payload).encode()
		self.send_response(status)
		if status == 302:
			self.send_header("Location", "/other")
		self.send_header("Content-Type", "application/json")
		self.send_header("Content-Length", str(len(response)))
		self.end_headers()
		self.wfile.write(response)

	do_GET = do_POST = handle_request

	def log_message(self, *args):
		pass


class CliTests(unittest.TestCase):
	def setUp(self):
		self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
		self.server.requests = []
		self.server.post_result = (200, {"package": "feasibility", "items": [{"status": "created"}, {"status": "unchanged"}]})
		self.server.get_result = (200, {
			"apiVersion": "placecontext.io/v1", "kind": "ProjectDefinitionInventory",
			"project": {"id": PROJECT, "name": "Feasibility", "path": "/project", "authToken": "private"},
			"jobs": [{
				"id": JOB, "name": "Collect evidence", "mapSourceKind": "code", "retryCount": 1,
				"retryDelaySeconds": 5, "concurrencyLimit": 4, "allowNetworkEgress": False,
				"allowApiInvocation": False, "mapEnv": {"API_KEY": "private"}, "mapFiles": ["private"],
			}],
			"workflows": [{"id": FLOW, "name": "Feasibility check", "stages": [
				{"jobIds": [JOB], "key": "collect", "nextStep": "$end", "gateKind": "wait", "delaySeconds": 3.0,
				 "condition": "private", "connectionSecret": "private", "elseStages": [{"jobIds": [], "instructions": "private"}]}
			]}],
		})
		worker = Thread(target=self.server.serve_forever, kwargs={"poll_interval": 0.01}, daemon=True)
		worker.start()
		self.addCleanup(worker.join)
		self.addCleanup(self.server.server_close)
		self.addCleanup(self.server.shutdown)
		directory = tempfile.TemporaryDirectory()
		self.addCleanup(directory.cleanup)
		self.work = Path(directory.name)
		self.file = self.work / "manifest.yaml"
		self.file.write_text(MANIFEST, encoding="utf-8")
		self.env = dict(os.environ, PLACECONTEXT_API_KEY=KEY,
						PLACECONTEXT_URL=f"http://127.0.0.1:{self.server.server_port}")

	def cli(self, *args, env=None, answers=None):
		executable = os.environ["PLACECONTEXT_TEST_EXECUTABLE"]
		return subprocess.run([executable, *map(str, args)], cwd=self.work,
			env=env or self.env, input=answers, text=True, capture_output=True, timeout=5)

	def installer_fixture(self):
		bin_dir = self.work / "fixture-bin"
		bin_dir.mkdir()
		record = self.work / "installer-args"
		curl = bin_dir / "curl"
		curl.write_text("""#!/bin/sh
while [ "$1" != --output ]; do shift; done
printf '#!/bin/sh\\nprintf "%%s\\\\n" "$@" > "$PC_FIXTURE_ARGS"\\n' > "$2"
""")
		curl.chmod(0o700)
		return dict(self.env, PATH=str(bin_dir) + os.pathsep + os.environ["PATH"],
					PC_FIXTURE_ARGS=str(record)), record

	def test_setup_local_defaults_and_declines_with_no_side_effects(self):
		env, record = self.installer_fixture()
		result = self.cli("setup", answers="\n\n\n\n", env=env)
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("Review installation (not started):", result.stdout)
		self.assertIn("Database: bundled-postgresql", result.stdout)
		self.assertIn("Portal port: 7700", result.stdout)
		self.assertNotIn(KEY, result.stdout + result.stderr)
		self.assertFalse(record.exists())
		self.assertEqual(self.server.requests, [])

	def test_setup_reprompts_then_installs_local_after_confirmation(self):
		env, record = self.installer_fixture()
		destination = self.work / "test install"
		result = self.cli("setup", "--install-dir", destination, "--version", "v0.1.26", "--plain",
			answers="invalid\nlocal\nsqlite\n\n0\n65536\n7788\nyes\n", env=env)
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("Choose: local, native, production.", result.stdout)
		self.assertIn("Choose: bundled-postgresql.", result.stdout)
		self.assertEqual(result.stdout.count("Enter a port from 1 to 65535."), 2)
		self.assertEqual(record.read_text().splitlines(),
						 ["--version", "v0.1.26", "--port", "7788", "--install-dir", str(destination)])
		self.assertFalse(list(self.work.glob("deployment*.yaml")))
		self.assertEqual(self.server.requests, [])

	def test_setup_native_dispatches_existing_linux_installer(self):
		env, record = self.installer_fixture()
		result = self.cli("setup", answers="native\nbundled-postgresql\n\n80\n7788\nyes\n", env=env)
		if platform.system() != "Linux":
			self.assertIn("native installation requires Linux x64 or ARM64", result.stderr)
			self.assertFalse(record.exists())
			return
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("Choose: dedicated-postgresql.", result.stdout)
		self.assertIn("Enter a port from 1024 to 65535.", result.stdout)
		self.assertIn("does not start the portal", result.stdout)
		self.assertEqual(record.read_text().splitlines(), ["--version", "latest", "--port", "7788", "--native"])
		self.assertEqual(self.server.requests, [])

	def test_install_requires_explicit_native_and_confirmation(self):
		help_result = self.cli("install", "--help")
		self.assertEqual(help_result.returncode, 0, help_result.stderr)
		self.assertIn("placecontext install --native", help_result.stdout)
		self.assertIn("requires --native", self.cli("install", "--confirm").stderr)
		result = self.cli("install", "--native", "--install-dir", self.work / "must-not-exist")
		self.assertNotEqual(result.returncode, 0)
		self.assertIn("nothing downloaded or installed", result.stderr)
		self.assertEqual(list(self.work.iterdir()), [self.file])
		self.assertEqual(self.server.requests, [])

	def test_setup_production_installs_only_against_confirmed_context(self):
		env, record = self.installer_fixture()
		kubectl = self.work / "fixture-bin" / "kubectl"
		kubectl.write_text("""#!/bin/sh
if [ "$1 $2" = 'config current-context' ]; then
	echo fixture-context
else
	printf '%s\\n' "$@" > "$PC_FIXTURE_ARGS.context"
fi
""")
		kubectl.chmod(0o700)
		bundle = self.work / "verified bundle"
		bundle.mkdir()
		image = "ghcr.io/bradlnz/placecontext@sha256:" + "a" * 64
		(bundle / "RUNTIME_IMAGE").write_text(image + "\n")
		(bundle / "install-production.sh").write_text("""#!/bin/sh
printf '%s\\n' "$@" > "$PC_FIXTURE_ARGS"
kubectl get nodes
""")
		answers = ("production\nbundled-postgresql\nself-operated-postgresql\n\n"
			"https://unsafe.example/path\nplacecontext..example\nplacecontext.example.com\n"
			"secret;echo-invalid\nproduction-tls\n")
		declined = self.cli("setup", "--release-bundle", bundle, answers=answers + "\n", env=env)
		self.assertEqual(declined.returncode, 0, declined.stderr)
		self.assertFalse(record.exists())
		result = self.cli("setup", "--release-bundle", bundle, answers=answers + "yes\n", env=env)
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("External PostgreSQL: self-operated-postgresql", result.stdout)
		self.assertIn('Kubernetes context: "fixture-context"', result.stdout)
		self.assertNotIn("echo-invalid", result.stdout)
		self.assertEqual(record.read_text().splitlines(), [
			"--image", image, "--hostname", "placecontext.example.com", "--tls-secret", "production-tls", "--managed-control-plane",
		])
		self.assertEqual(Path(str(record) + ".context").read_text().splitlines(),
						 ["--context", "fixture-context", "get", "nodes"])
		self.assertEqual(self.server.requests, [])

	def test_setup_rejects_missing_production_bundle_before_installer(self):
		env, record = self.installer_fixture()
		result = self.cli("setup", "--release-bundle", self.work / "missing",
						  answers="production\n\n\nplacecontext.example.com\n\nyes\n", env=env)
		self.assertNotEqual(result.returncode, 0)
		self.assertIn("checksum-verified extracted release bundle", result.stderr)
		self.assertFalse(record.exists())

	def test_setup_cancel_decline_and_eof_never_start_installer(self):
		env, record = self.installer_fixture()
		for answers in ("cancel\n", "production\n", "\n\n\n", "\n\n\nno\n"):
			with self.subTest(answers=answers):
				result = self.cli("setup", answers=answers, env=env)
				self.assertEqual(result.returncode, 0, result.stderr)
				self.assertIn("No installer was started.", result.stdout)
				self.assertFalse(record.exists())
		self.assertEqual(self.server.requests, [])

	def test_export_preserves_topology_and_excludes_all_unlisted_fields(self):
		first = self.cli("project", "export", "--project", PROJECT)
		second = self.cli("project", "export", "--project", PROJECT)
		self.assertEqual(first.returncode, 0, first.stderr)
		self.assertEqual(first.stdout, second.stdout)
		self.assertNotIn("private", first.stdout)
		stage = yaml.safe_load(first.stdout)["workflows"][0]["stages"][0]
		self.assertEqual(stage["jobIds"], [JOB])
		self.assertEqual(stage["nextStep"], "$end")
		self.assertEqual(stage["delaySeconds"], 3)
		self.assertEqual(stage["elseStages"], [{"jobIds": []}])
		self.assertEqual(self.server.requests, [("GET", f"/api/v1/projects/{PROJECT}/definition-inventory", KEY, None)] * 2)
		self.file.write_text(first.stdout, encoding="utf-8")
		self.assertIn("for review, not apply", self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm").stderr)
		self.assertEqual(len(self.server.requests), 2)

	def test_file_export_never_overwrites_an_existing_file(self):
		unchanged = self.file.read_text()
		result = self.cli("project", "export", "--project", PROJECT, "--output", self.file)
		self.assertEqual(result.returncode, 1)
		self.assertEqual(self.file.read_text(), unchanged)

	def test_auth_and_exact_target_match_are_required(self):
		self.server.get_result[1]["project"]["id"] = JOB
		result = self.cli("project", "export", "--project", PROJECT)
		self.assertEqual(result.returncode, 1)
		self.assertIn("different project", result.stderr)
		self.env.pop("PLACECONTEXT_API_KEY")
		self.assertIn("Set PLACECONTEXT_API_KEY", self.cli("project", "export", "--project", PROJECT).stderr)
		self.assertEqual(len(self.server.requests), 1)

	def test_validate_and_unconfirmed_apply_never_contact_the_deployment(self):
		self.assertEqual(self.cli("code", "validate", self.file).returncode, 0)
		result = self.cli("code", "apply", self.file, "--project", PROJECT)
		self.assertIn("Nothing sent", result.stderr)
		self.assertFalse(self.server.requests)

	def test_nested_manifest_validate_and_apply(self):
		manifest = yaml.safe_load(MANIFEST)
		manifest["version"] = 8
		child = manifest["workflows"][0]
		child["steps"][0].pop("delaySeconds")
		parent = {"key": "report", "name": "Report", "steps": [
			{"type": "subWorkflow", "key": "collect", "childWorkflow": "feasibility", "nextStep": "$end"},
		]}
		manifest["workflows"].insert(0, parent)
		self.server.post_result = (200, {"package": "feasibility", "items": [{"status": "created"}] * 3})
		self.file.write_text(yaml.safe_dump(manifest), encoding="utf-8")

		result = self.cli("code", "validate", self.file)
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertEqual(self.server.requests, [])
		result = self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm")
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertEqual(self.server.requests, [
			("POST", f"/api/v1/projects/{PROJECT}/code/sync?overwrite=false", KEY, manifest),
		])

		parent["steps"][0]["childWorkflow"] = "missing"
		self.file.write_text(yaml.safe_dump(manifest), encoding="utf-8")
		result = self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm")
		self.assertIn("same manifest", result.stderr)
		self.assertEqual(len(self.server.requests), 1)

	def test_apply_posts_exact_definition_and_never_forces(self):
		result = self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm")
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("1 created", result.stdout)
		actual = self.server.requests[0]
		self.assertEqual(actual, ("POST", f"/api/v1/projects/{PROJECT}/code/sync?overwrite=false", KEY, yaml.safe_load(MANIFEST)))

		self.server.post_result = (409, {"error": "private-invalid-definition"})
		result = self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm")
		self.assertEqual(result.returncode, 1)
		self.assertIn("drift", result.stderr)
		self.assertNotIn("private", result.stderr)
		self.assertEqual(len(self.server.requests), 2)

	def test_jobs_push_only_accepts_jobs_only_manifests(self):
		result = self.cli("jobs", "push", self.file, "--project", PROJECT, "--confirm")
		self.assertEqual(result.returncode, 1)
		self.assertFalse(self.server.requests)
		content = yaml.safe_load(MANIFEST)
		content["workflows"] = []
		self.file.write_text(yaml.safe_dump(content))
		self.server.post_result = (200, {"package": "feasibility", "items": [{"status": "updated"}]})
		self.assertEqual(self.cli("jobs", "push", self.file, "--project", PROJECT, "--confirm").returncode, 0)
		self.assertEqual(self.server.requests[0][-1], content)

	def test_apply_current_versions_preserves_restrictions_and_counts_all_definitions(self):
		content = yaml.safe_load(MANIFEST)
		content["queues"] = [{"key": "incoming", "name": "Incoming", "workflow": "feasibility", "enabled": False}]
		for version in (5, 6, 7):
			with self.subTest(version=version):
				content["version"] = version
				if version == 6:
					content["workflows"][0]["steps"] = [{
						"type": "agentTask", "instructions": "Classify the request", "responseField": "classification",
						"key": "classify", "nextStep": "$end", "mcp": {"connectionId": JOB, "tools": ["search"]},
					}]
				if version == 7:
					content["agents"] = [{"key": "reviewer", "name": "Reviewer", "mcpConnectionIds": [JOB]}]
					content["workflows"][0]["steps"][0]["agentKey"] = "reviewer"
				self.file.write_text(yaml.safe_dump(content))
				self.assertEqual(self.cli("code", "validate", self.file).returncode, 0)
				count = 4 if version == 7 else 3
				self.server.post_result = (200, {"package": "feasibility", "items": [{"status": "created"}] * count})
				result = self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm")
				self.assertEqual(result.returncode, 0, result.stderr)
				self.assertIn(f"{count} created", result.stdout)
				self.assertEqual(self.server.requests[-1], ("POST", f"/api/v1/projects/{PROJECT}/code/sync?overwrite=false", KEY, content))
		self.assertEqual(len(self.server.requests), 3)

	def test_version_mismatches_and_invalid_mcp_shape_never_contact_server(self):
		for version, extra, step_patch, error in (
			(4, {"queues": [{"key": "incoming", "name": "Incoming", "workflow": "feasibility"}]}, {}, "version 5"),
			(5, {}, {"mcp": {"connectionId": JOB, "tools": ["search"]}}, "version 6"),
			(5, {}, {"agentKey": "reviewer"}, "version 7"),
			(6, {}, {}, "requires a step MCP restriction"),
			(6, {}, {"mcp": {"connectionId": JOB, "tools": ["*"]}}, "literal tool names"),
			(6, {}, {"mcp": {"connectionId": JOB, "tools": ["search"], "token": "private"}}, "step MCP restriction"),
			(7, {}, {}, "required in manifest version 7"),
			(8, {}, {}, "requires a sub-workflow"),
			(9, {}, {}, "integer from 1"),
		):
			with self.subTest(version=version, error=error):
				content = yaml.safe_load(MANIFEST)
				content.update(extra, version=version)
				content["workflows"][0]["steps"][0].update(step_patch)
				self.file.write_text(yaml.safe_dump(content))
				result = self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm")
				self.assertEqual(result.returncode, 1)
				self.assertIn(error, result.stderr)
				self.assertNotIn("private", result.stderr)
		self.assertFalse(self.server.requests)

	def test_jobs_push_refuses_nonempty_queue_and_agent_definitions(self):
		for version, key, values in (
			(5, "queues", [{"key": "incoming", "name": "Incoming", "workflow": "elsewhere"}]),
			(7, "agents", [{"key": "reviewer", "name": "Reviewer"}]),
		):
			with self.subTest(key=key):
				content = yaml.safe_load(MANIFEST)
				content.update(version=version, workflows=[])
				content[key] = values
				self.file.write_text(yaml.safe_dump(content))
				result = self.cli("jobs", "push", self.file, "--project", PROJECT, "--confirm")
				self.assertEqual(result.returncode, 1)
				self.assertIn("use code apply", result.stderr)
		self.assertFalse(self.server.requests)

	def test_unsupported_native_payload_and_ambiguous_yaml_are_rejected(self):
		cases = (MANIFEST + "\nversion: 2", "a: &a b\nb: *a", "a: !!python/object/apply:os.system ['x']",
				 MANIFEST.replace("defaults: {}", "defaults: {}\n    mapEnv: {API_KEY: secret}"))
		for bad in cases:
			with self.subTest(bad=bad):
				self.file.write_text(bad)
				result = self.cli("code", "apply", self.file, "--project", PROJECT, "--confirm")
				self.assertEqual(result.returncode, 1)
				self.assertNotIn("secret", result.stderr)
		self.assertFalse(self.server.requests)

	def test_redirects_dont_forward_credentials_and_liveness_sends_no_key(self):
		self.server.get_result = (302, {"untrusted": "destination"})
		self.assertEqual(self.cli("project", "export", "--project", PROJECT).returncode, 1)
		self.assertEqual(len(self.server.requests), 1)
		result = self.cli("deployment", "status")
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertEqual(self.server.requests[1], ("GET", "/healthz", None, None))
		self.assertEqual(self.cli("--endpoint", "http://example.test", "deployment", "status").returncode, 1)
		self.assertEqual(len(self.server.requests), 2)


if __name__ == "__main__":
	unittest.main()

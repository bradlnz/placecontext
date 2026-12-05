import json
import os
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

	def test_setup_local_defaults_and_with_no_side_effects(self):
		result = self.cli("setup", answers="\n\n\n")
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("Deployment plan (not applied):", result.stdout)
		self.assertIn("database: bundled-postgresql", result.stdout)
		self.assertIn("bash ./install.sh --port 7700", result.stdout)
		self.assertNotIn(KEY, result.stdout + result.stderr)
		self.assertEqual(list(self.work.iterdir()), [self.file])
		self.assertEqual(self.server.requests, [])

	def test_setup_reprompts_and_saves_only_after_confirmation(self):
		destination = self.work / "deployment.yaml"
		result = self.cli("setup", "--output", destination,
			answers="invalid\nlocal\nsqlite\n\n0\n65536\n7788\nyes\n")
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("Choose: local, native, production.", result.stdout)
		self.assertIn("Choose: bundled-postgresql.", result.stdout)
		self.assertEqual(result.stdout.count("Enter a port from 1 to 65535."), 2)
		self.assertEqual(yaml.safe_load(destination.read_text()), {
			"apiVersion": "placecontext.io/v1", "kind": "DeploymentSetupPlan",
			"deployment": "local", "database": "bundled-postgresql", "port": 7788,
		})
		self.assertNotEqual(self.cli("code", "validate", destination).returncode, 0)
		self.assertEqual(self.server.requests, [])

	def test_setup_native_shows_review_only_docker_free_plan(self):
		destination = self.work / "native.yaml"
		result = self.cli("setup", "--output", destination,
			answers="native\nbundled-postgresql\n\n80\n7788\nyes\n")
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("Choose: dedicated-postgresql.", result.stdout)
		self.assertIn("Enter a port from 1024 to 65535.", result.stdout)
		self.assertIn("placecontext install --native --port 7788 --confirm", result.stdout)
		self.assertIn("Nothing was installed.", result.stdout)
		self.assertEqual(yaml.safe_load(destination.read_text()), {
			"apiVersion": "placecontext.io/v1", "kind": "DeploymentSetupPlan",
			"deployment": "native", "database": "dedicated-postgresql", "port": 7788,
		})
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

	def test_setup_production_requires_safe_names_and_external_postgresql(self):
		result = self.cli("setup", answers=(
			"production\nbundled-postgresql\nself-operated-postgresql\nself-operated\n"
			"https://unsafe.example/path\nplacecontext..example\nplacecontext.example.com\n"
			"secret;echo-invalid\nproduction-tls\n"
		))
		self.assertEqual(result.returncode, 0, result.stderr)
		self.assertIn("database: self-operated-postgresql", result.stdout)
		self.assertIn("at least three Ready control-plane nodes", result.stdout)
		self.assertIn("external HA PostgreSQL", result.stdout)
		self.assertIn(' --hostname placecontext.example.com --tls-secret production-tls', result.stdout)
		self.assertNotIn("--managed-control-plane", result.stdout)
		self.assertNotIn("echo-invalid", result.stdout)
		self.assertEqual(self.server.requests, [])

		managed = self.cli("setup", answers="production\n\n\nplacecontext.example.com\n\n")
		self.assertEqual(managed.returncode, 0, managed.stderr)
		self.assertIn("database: managed-postgresql", managed.stdout)
		self.assertIn("--tls-secret placecontext-tls --managed-control-plane", managed.stdout)
		self.assertEqual(self.server.requests, [])

	def test_setup_cancel_decline_and_eof_do_not_save(self):
		for answers in ("cancel\n", "production\n", "\n\n\n", "\n\n\nno\n"):
			with self.subTest(answers=answers):
				destination = self.work / "deployment.yaml"
				result = self.cli("setup", "--output", destination, answers=answers)
				self.assertEqual(result.returncode, 0, result.stderr)
				self.assertFalse(destination.exists())
		self.assertEqual(self.server.requests, [])

	def test_setup_output_never_overwrites_existing_plan_or_symlink(self):
		symlink = self.work / "link.yaml"
		symlink.symlink_to(self.file)
		for path in (self.file, symlink):
			with self.subTest(path=path):
				result = self.cli("setup", "--output", path, answers="\n\n\nyes\n")
				self.assertNotEqual(result.returncode, 0)
				self.assertIn("existing files are never replaced", result.stderr)
				self.assertEqual(self.file.read_text(), MANIFEST)
		self.assertTrue(symlink.is_symlink())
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

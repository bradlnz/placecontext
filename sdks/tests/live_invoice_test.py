#!/usr/bin/env python3
"""Opt-in live invoice routing checks for an isolated, loopback v8 PlaceContext sandbox."""

import argparse
import json
import os
import subprocess
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid


class NoRedirect(urllib.request.HTTPRedirectHandler):
	def redirect_request(self, *args, **kwargs):
		return None


def object_response(endpoint, path, key, body, *, mcp=False):
	headers = {"X-Api-Key": key, "Content-Type": "application/json"}
	if mcp:
		headers.update({"Accept": "application/json, text/event-stream", "MCP-Protocol-Version": "2025-06-18"})
	request = urllib.request.Request(
		endpoint + path, data=json.dumps(body).encode("utf-8"), headers=headers
	)
	opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
	try:
		with opener.open(request, timeout=15) as response:
			raw = response.read().decode("utf-8")
			if response.headers.get_content_type() == "text/event-stream":
				raw = next(line[6:] for line in raw.splitlines() if line.startswith("data: "))
			return json.loads(raw)
	except urllib.error.HTTPError as exc:
		raise RuntimeError(f"{path} returned HTTP {exc.code}; check the sandbox and credentials.") from None


def mcp_call(endpoint, key, name, arguments):
	reply = object_response(endpoint, "/mcp", key, {
		"jsonrpc": "2.0", "id": 1, "method": "tools/call",
		"params": {"name": name, "arguments": arguments},
	}, mcp=True)
	result = reply.get("result")
	if not result or result.get("isError"):
		raise RuntimeError(f"{name} failed in the sandbox.")
	return json.loads(result["content"][0]["text"])


def wait_for_run(endpoint, key, run, worker):
	deadline = time.monotonic() + 90
	while time.monotonic() < deadline:
		if worker.poll() is not None:
			raise RuntimeError("The SDK worker exited before the run finished.")
		view = mcp_call(endpoint, key, "get_job_chain_submission", {"trackingId": run["trackingId"]})
		if view.get("terminal"):
			if view.get("status") != "Succeeded":
				raise RuntimeError(f"Expected a successful sandbox run, got {view.get('status')}.")
			return view
		time.sleep(0.5)
	raise TimeoutError("Workflow did not finish in 90 seconds.")


def verify(args, api_key, pat):
	endpoint = args.endpoint.rstrip("/")
	path = f"/api/v1/projects/{args.project}/code"
	command = [arg for arg in args.command]
	if command and command[0] == "--":
		command = command[1:]
	if not command:
		raise ValueError("Provide the published-package consumer command after --.")

	def sync():
		try:
			result = subprocess.run([*command, "sync", endpoint, str(args.project)], check=True,
				capture_output=True, text=True, timeout=30)
		except subprocess.CalledProcessError as exc:
			raise RuntimeError(f"SDK sync exited with code {exc.returncode}.") from None
		return json.loads(result.stdout)["items"]

	first, second = sync(), sync()
	ids = {item["key"]: item["id"] for item in first}
	assert ids == {item["key"]: item["id"] for item in second}, "Re-sync changed definition IDs"
	assert all(item["status"] == "unchanged" for item in second), "Re-sync rewrote definitions"
	assert "invoice-evidence" in ids and "invoice-exception" in ids
	cases = (
		("exact match", {"expectedCents": 10000, "invoiceCents": 10000}, "matched", args.match, args.escalate),
		("mismatch", {"expectedCents": 10000, "invoiceCents": 10900}, "escalated", args.escalate, args.match),
		("malformed amount", {"expectedCents": 10000, "invoiceCents": "bad-amount"}, "escalated", args.escalate, args.match),
		("missing amount", {"invoiceCents": 10000}, "escalated", args.escalate, args.match),
	)
	worker = subprocess.Popen([*command, "worker", endpoint, str(args.project)],
		stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
	try:
		for name, payload, status, selected, other in cases:
			run = object_response(endpoint, path + "/invoke", api_key, {
				"package": args.package, "path": "workflows/invoice-exception", "input": payload,
			})
			assert run["definitionId"] == ids["invoice-exception"], "Invoked the wrong workflow"
			view = wait_for_run(endpoint, pat, run, worker)
			assert view["chainRunId"] == run["runId"], "Receipt drifted to another run"
			assert view["inputRequest"] is None, "The deterministic path requested human input"
			steps = view["steps"]
			assert steps[0]["status"] == "Succeeded", "Nested evidence step did not succeed"
			terminal = [s for s in steps if s["jobId"] == ids[selected] and s["status"] == "Succeeded" and s["runId"]]
			assert len(terminal) == 1, "The selected terminal job did not run exactly once"
			assert all(s["jobId"] != ids[other] or (s["status"] == "Skipped" and not s["runId"])
				for s in steps), "The opposite branch ran"
			job = mcp_call(endpoint, pat, "get_job_run", {"runId": terminal[0]["runId"]})
			shards = job.get("ShardResults", job.get("shardResults"))
			assert len(shards) == 1
			artifact = shards[0].get("Artifact", shards[0].get("artifact"))
			assert json.loads(artifact)["status"] == status, "Worker returned the wrong decision"
			print(f"{args.package}: {name} -> {status}")
	finally:
		worker.terminate()
		try:
			worker.wait(timeout=8)
		except subprocess.TimeoutExpired:
			worker.kill()
			worker.wait()


def main():
	parser = argparse.ArgumentParser(description=__doc__)
	parser.add_argument("--endpoint", required=True, help="HTTP loopback origin of a disposable sandbox")
	parser.add_argument("--project", required=True, type=uuid.UUID)
	parser.add_argument("--package", required=True, help="Consumer application package key")
	parser.add_argument("--match", required=True, help="SDK job key on the matched route")
	parser.add_argument("--escalate", required=True, help="SDK job key on the escalated route")
	parser.add_argument("command", nargs=argparse.REMAINDER, help="Consumer command installed from the public SDK")
	args = parser.parse_args()
	endpoint = urllib.parse.urlsplit(args.endpoint)
	if (endpoint.scheme != "http" or endpoint.hostname not in {"127.0.0.1", "::1"} or endpoint.port is None
		or endpoint.username is not None or endpoint.password is not None or endpoint.path not in {"", "/"}
		or endpoint.query or endpoint.fragment):
		parser.error("--endpoint must be a literal HTTP loopback origin with explicit port")
	api_key = os.getenv("PLACECONTEXT_API_KEY")
	pat = os.getenv("PLACECONTEXT_TEST_MCP_TOKEN")
	if not api_key or not pat:
		parser.error("Set PLACECONTEXT_API_KEY and PLACECONTEXT_TEST_MCP_TOKEN for the disposable sandbox")
	verify(args, api_key, pat)


if __name__ == "__main__":
	main()

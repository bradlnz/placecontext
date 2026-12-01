"""Check .NET SDK data reads through the connected-worker entry point."""
import json
import os
from pathlib import Path
import subprocess
from threading import Thread
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from tempfile import TemporaryDirectory
import unittest

DOTNET = os.environ.get("DOTNET", "dotnet")
ROOT = Path(__file__).resolve().parents[2]
PROJECT = "70000000-0000-0000-0000-000000000001"
INVOCATION = "70000000-0000-0000-0000-000000000002"
LEASE = "70000000-0000-0000-0000-000000000003"
FIXTURE = """
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PlaceContext.Sdk;

var app = new PlaceContextApp("feasibility").Register<Jobs>();
await app.RunAsync(args);

public sealed class Jobs
{
    [Job("prepare")]
    public static async Task<SdkDataQueryResult> Prepare(string address, SdkInvocationContext data, CancellationToken token)
    {
        return await data.QueryDataAsync("site-address",
            new Dictionary<string, object?> { ["address"] = address }, token);
    }
}
"""


class Handler(BaseHTTPRequestHandler):
	def do_POST(self):
		if self.headers.get("Transfer-Encoding") == "chunked":
			chunks = []
			while size := int(self.rfile.readline().strip().split(b";", 1)[0], 16):
				chunks.append(self.rfile.read(size))
				self.rfile.readline()
			body = json.loads(b"".join(chunks))
		else:
			body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
		self.server.requests.append((self.path, self.headers.get("Authorization"), body))
		status, result = 200, {}
		if self.path.endswith("/sdk/claim"):
			result = {"accepted": True, "work": {"id": INVOCATION, "lease": LEASE, "function": "prepare",
				"input": {"address": "O'Brien Road", "data": {"apiKey": "untrusted"}}}}
		elif self.path.endswith("/sdk/data/query"):
			if self.server.deny:
				status, result = 403, {"error": "private-sentinel"}
			else:
				result = {"columns": ["address"], "rows": [["O'Brien Road"]], "affectedRows": 0, "truncated": False}
		payload = json.dumps(result).encode()
		self.send_response(status)
		self.send_header("Content-Type", "application/json")
		self.send_header("Content-Length", str(len(payload)))
		self.end_headers()
		self.wfile.write(payload)

	def log_message(self, *_):
		pass


class ConnectedWorkerTest(unittest.TestCase):
	@classmethod
	def setUpClass(cls):
		workspace = TemporaryDirectory(prefix="placecontext-sdk-data-")
		cls.addClassCleanup(workspace.cleanup)
		work = Path(workspace.name)
		(work / "Program.cs").write_text(FIXTURE, encoding="utf-8")
		sdk = ROOT / "sdks/dotnet/PlaceContext.Sdk/PlaceContext.Sdk.csproj"
		project = work / "Fixture.csproj"
		project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
			'<TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup>'
			f'<ItemGroup><ProjectReference Include="{sdk}" /></ItemGroup></Project>')
		subprocess.run([DOTNET, "build", str(project), "--disable-build-servers", "-m:1",
			"-p:UseSharedCompilation=false", "--nologo"], check=True, timeout=45)
		cls.command = [DOTNET, str(work / "bin/Debug/net10.0/Fixture.dll")]

	def run_worker(self, *, deny):
		server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
		server.requests = []
		server.deny = deny
		thread = Thread(target=server.serve_forever, daemon=True)
		thread.start()
		try:
			result = subprocess.run([*self.command, "worker", f"http://127.0.0.1:{server.server_port}", PROJECT, "--once"],
				env=dict(os.environ, PLACECONTEXT_API_KEY="local-test-key"), capture_output=True, text=True, timeout=15)
			self.assertEqual(0, result.returncode, result.stderr)
			return {route.split(f"/{PROJECT}/")[1]: (authorization, body) for route, authorization, body in server.requests}
		finally:
			server.shutdown()
			server.server_close()
			thread.join()

	def test_only_scoped_query_data_reaches_the_callback(self):
		requests = self.run_worker(deny=False)
		registration = requests["code/sync?overwrite=false"][1]
		self.assertEqual(["address"], [item["name"] for item in registration["jobs"][0]["parameters"]])
		auth, query = requests["sdk/data/query"]
		self.assertEqual("Bearer local-test-key", auth)
		self.assertEqual({"id": INVOCATION, "lease": LEASE, "queryName": "site-address",
			"parameters": {"address": "O'Brien Road"}}, query)
		self.assertEqual({"columns": ["address"], "rows": [["O'Brien Road"]], "truncated": False},
			requests["sdk/complete"][1]["output"])

	def test_query_rejection_does_not_expose_server_error_payload(self):
		requests = self.run_worker(deny=True)
		message = requests["sdk/complete"][1]["error"]
		self.assertIn("unavailable for this SDK invocation", message)
		self.assertNotIn("private-sentinel", message)

if __name__ == "__main__":
	unittest.main()

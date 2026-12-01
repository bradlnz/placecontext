"""Cross-language manifest, invocation and HTTP contract checks using only the standard library.

Build the .NET example first. DOTNET can point to a private SDK installation.
"""
import http.server
import json
import os
from pathlib import Path
import subprocess
import threading
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
COMMANDS = {
    "java": [],
    "python": ["python3", "sdks/examples/orders.py"],
    "node": ["node", "sdks/examples/orders.mjs"],
    "ruby": ["ruby", "sdks/examples/orders.rb"],
    "dotnet": [os.environ.get("DOTNET", "dotnet"), "sdks/examples/dotnet/bin/Debug/net10.0/Orders.dll"],
}


def read_json(handler):
    body = b""
    if handler.headers.get("Transfer-Encoding") == "chunked":
        while (size := int(handler.rfile.readline().strip(), 16)):
            body += handler.rfile.read(size)
            handler.rfile.read(2)
        handler.rfile.read(2)
    else:
        body = handler.rfile.read(int(handler.headers["Content-Length"]))
    return json.loads(body)


class SdkTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.java_classes = tempfile.TemporaryDirectory(prefix="placecontext-java-tests-")
        classpath = os.environ.get("JAVA_SDK_CLASSPATH")
        if not classpath:
            gson = Path(os.environ.get("GSON_JAR", Path.home() / ".m2/repository/com/google/code/gson/gson/2.15.0/gson-2.15.0.jar"))
            if not gson.is_file():
                raise RuntimeError("Build sdks/java with Maven first, or set GSON_JAR to the Gson 2.15.0 jar")
            sources = sorted((ROOT / "sdks/java/src/main/java").rglob("*.java")) + sorted((ROOT / "sdks/examples/java").glob("*.java"))
            subprocess.run(["javac", "-parameters", "-cp", str(gson), "-d", cls.java_classes.name, *map(str, sources)], check=True)
            classpath = cls.java_classes.name + os.pathsep + str(gson)
        COMMANDS["java"] = ["java", "-cp", classpath, "Orders"]

    @classmethod
    def tearDownClass(cls):
        cls.java_classes.cleanup()

    def run_sdk(self, language, *args, payload=None, key="prepare", check=True):
        env = dict(os.environ, PYTHONPATH=str(ROOT / "sdks/python"), PYTHONDONTWRITEBYTECODE="1",
                   PLACECONTEXT_FUNCTION=key, PLACECONTEXT_API_KEY="test-key")
        return subprocess.run(COMMANDS[language] + (list(args) if args else ["invoke", key]), input=json.dumps(payload or {}),
                              text=True, capture_output=True, cwd=ROOT, env=env, check=check, timeout=20)

    def test_manifests_and_execution(self):
        for language in COMMANDS:
            with self.subTest(language=language):
                manifest = json.loads(self.run_sdk(language, "manifest").stdout)
                self.assertEqual(2, manifest["version"])
                self.assertNotIn("image", manifest)
                prepare = next(j for j in manifest["jobs"] if j["key"] == "prepare")
                self.assertEqual({"customer": "Ada", "quantity": 2}, prepare["defaults"])
                wait = next(j for j in manifest["jobs"] if j["key"] == "wait")
                self.assertEqual(["seconds"], [p["name"] for p in wait["parameters"]])
                self.assertEqual(["text", "integer"], [p["type"] for p in prepare["parameters"]])
                steps = next(w for w in manifest["workflows"] if w["key"] == "order")["steps"]
                self.assertEqual(["job", "agentInput", "humanInput", "job", "job"], [s["type"] for s in steps])
                self.assertEqual(["prepare", "review", "approval", "complete", "decline"], [s["key"] for s in steps])
                self.assertEqual(["review", "approval", "complete", "$end", "$end"], [s["nextStep"] for s in steps])
                self.assertEqual("decline", steps[3]["elseStep"])
                cancellation = next(w for w in manifest["workflows"] if w["key"] == "cancellation")
                self.assertNotIn("key", cancellation["steps"][0])
                self.assertEqual({"customer": "Grace", "approved": False, "status": "declined"},
                    json.loads(self.run_sdk(language, key="decline", payload={"customer": "Grace"}).stdout))
                self.assertEqual("yesNo", steps[2]["responseType"])
                self.assertEqual("eq:approved:true", steps[3]["when"])
                self.assertEqual({"customer": "Ada", "quantity": 2}, json.loads(self.run_sdk(language).stdout))
                self.assertEqual({"customer": "Grace", "quantity": 3}, json.loads(self.run_sdk(language, payload={"customer": "Grace", "quantity": 3, "priorStep": "ignored"}).stdout))
                self.assertEqual(True, json.loads(self.run_sdk(language, key="complete", payload={"approved": True}).stdout)["approved"])
                self.assertNotEqual(0, self.run_sdk(language, key="unknown", check=False).returncode)

    def test_sync_requires_explicit_overwrite_and_reports_conflicts(self):
        requests = []

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                requests.append((self.path, self.headers.get("Authorization"), read_json(self)))
                self.send_response(200 if self.path.endswith("overwrite=true") else 409)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(b'{"items":[]}' if self.path.endswith("overwrite=true") else b'{"error":"UI edit needs explicit overwrite"}')

            def log_message(self, *_):
                pass

        with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                for language in COMMANDS:
                    with self.subTest(language=language):
                        args = ("sync", f"http://127.0.0.1:{server.server_port}", "11111111-1111-1111-1111-111111111111")
                        self.assertNotEqual(0, self.run_sdk(language, *args, check=False).returncode)
                        self.assertTrue(requests[-1][0].endswith("overwrite=false"))
                        self.assertEqual({"items": []}, json.loads(self.run_sdk(language, *args, "--overwrite").stdout))
                        self.assertEqual("Bearer test-key", requests[-1][1])
                        self.assertEqual(2, requests[-1][2]["version"])
            finally:
                server.shutdown()
                thread.join()

    def test_configured_path_invocation_status_and_cancellation(self):
        requests = []
        receipt = dict(kind="workflow", definitionId="44444444-4444-4444-4444-444444444444",
            runId="22222222-2222-2222-2222-222222222222", trackingId="33333333-3333-3333-3333-333333333333", status="Queued")

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                requests.append((self.path, self.headers.get("Authorization"), read_json(self)))
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(json.dumps(dict(receipt, status="Cancelled") if self.path.endswith("/cancel") else receipt).encode())

            def log_message(self, *_):
                pass

        with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                for language in COMMANDS:
                    with self.subTest(language=language):
                        endpoint = f"http://127.0.0.1:{server.server_port}"
                        project = "11111111-1111-1111-1111-111111111111"
                        for path in ("jobs/prepare", "workflows/order"):
                            result = self.run_sdk(language, "invoke-path", endpoint, project, path, payload={"customer": "Grace"})
                            self.assertEqual(receipt, json.loads(result.stdout))
                            self.assertEqual(f"/api/v1/projects/{project}/code/invoke", requests[-1][0])
                            self.assertEqual("Bearer test-key", requests[-1][1])
                            self.assertEqual(dict(package=f"orders-{language}", path=path, input={"customer": "Grace"}), requests[-1][2])
                        self.assertEqual(receipt, json.loads(self.run_sdk(language, "status", endpoint, project, payload=receipt).stdout))
                        self.assertEqual("Cancelled", json.loads(self.run_sdk(language, "cancel", endpoint, project, payload=receipt).stdout)["status"])
                        self.assertEqual(receipt, requests[-1][2])
                        count = len(requests)
                        self.assertNotEqual(0, self.run_sdk(language, "invoke-path", "", project, "jobs/prepare", check=False).returncode)
                        self.assertNotEqual(0, self.run_sdk(language, "invoke-path", endpoint + "?secret=x", project, "jobs/prepare", check=False).returncode)
                        self.assertEqual(count, len(requests))
            finally:
                server.shutdown()
                thread.join()

    def test_workers_receive_calls_and_push_results_or_errors(self):
        completed = []
        selected = ["prepare"]

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                payload = read_json(self)
                response = {"accepted": True}
                if self.path.endswith("/claim"):
                    response["work"] = {"id": "22222222-2222-2222-2222-222222222222",
                        "lease": "33333333-3333-3333-3333-333333333333", "function": selected[0],
                        "input": {"customer": "Grace", "quantity": 7}, "deadline": "2099-01-01T00:00:00Z"}
                if self.path.endswith("/complete"):
                    completed.append(payload)
                if "/code/sync" in self.path:
                    assert "image" not in payload
                self.send_response(409 if self.path.endswith("/heartbeat") and selected[0] == "wait" else 200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(json.dumps(response).encode())

            def log_message(self, *_):
                pass

        with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                for language in COMMANDS:
                    for function in ("prepare", "unknown", "wait"):
                        with self.subTest(language=language, function=function):
                            selected[0] = function
                            count = len(completed)
                            self.run_sdk(language, "worker", f"http://127.0.0.1:{server.server_port}",
                                "11111111-1111-1111-1111-111111111111", "--once")
                            if function == "wait":
                                self.assertEqual(count, len(completed), "Cancelled work must not submit a result")
                                continue
                            value = completed[-1]
                            self.assertEqual("33333333-3333-3333-3333-333333333333", value["lease"])
                            if function == "prepare":
                                self.assertEqual({"customer": "Grace", "quantity": 7}, value["output"])
                            else:
                                self.assertTrue(value["error"])
            finally:
                server.shutdown()
                thread.join()


if __name__ == "__main__":
    unittest.main()

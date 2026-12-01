import asyncio
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from threading import Thread
import unittest

from placecontext import App, CancellationToken, SdkInvocationContext


PROJECT = "70000000-0000-0000-0000-000000000001"
INVOCATION = "70000000-0000-0000-0000-000000000002"
LEASE = "70000000-0000-0000-0000-000000000003"
RESULT = {"columns": ["address", "zone"], "rows": [["O'Brien Road", None]], "truncated": False}


class Handler(BaseHTTPRequestHandler):
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        self.server.requests.append((self.path, self.headers.get("Authorization"), body))
        status, reply = 200, {}
        if self.path.endswith("/sdk/claim"):
            reply = {"work": {"id": INVOCATION, "lease": LEASE, "function": "prepare",
                              "input": {"address": "O'Brien Road", "data": {"lease": "untrusted"}}}}
        if self.path.endswith("/sdk/data/query"):
            status = self.server.status
            reply = dict(RESULT, affectedRows=0, extra="private-sentinel") if status == 200 else {"error": "private-sentinel"}
        payload = json.dumps(reply).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        if status == 307:
            self.send_header("Location", "http://127.0.0.1:%d/outside" % self.server.server_port)
        self.end_headers()
        self.wfile.write(payload)

    def log_message(self, *_):
        pass


@contextmanager
def worker_server(status=200):
    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        server.status, server.requests = status, []
        thread = Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield f"http://127.0.0.1:{server.server_port}", server.requests
        finally:
            server.shutdown()
            thread.join()


class SdkDataTest(unittest.TestCase):
    def run_worker(self, status):
        readme = Path(__file__).resolve().parents[1] / "README.md"
        section = readme.read_text(encoding="utf-8").split("## Read approved project data from a connected job", 1)[1]
        snippet = re.search(r"```python\n(.*?)```", section, re.S).group(1)
        with worker_server(status) as (url, requests):
            output = subprocess.run(
                [sys.executable, "-c", snippet, "worker", url, PROJECT, "--once"],
                env=dict(os.environ, PLACECONTEXT_API_KEY="local-test-key"), capture_output=True, text=True, timeout=10,
            )
            self.assertEqual(0, output.returncode, output.stderr)
            expected = f"/api/v1/projects/{PROJECT}/"
            self.assertTrue(all(path.startswith(expected) for path, _, _ in requests))
            return {path.removeprefix(expected): (token, payload) for path, token, payload in requests}

    def test_worker_invokes_only_the_scoped_query_and_excludes_context_from_schema(self):
        requests = self.run_worker(200)
        self.assertEqual(["address"], [p["name"] for p in requests["code/sync?overwrite=false"][1]["jobs"][0]["parameters"]])
        self.assertEqual({"package": "feasibility"}, requests["sdk/claim"][1])
        auth, body = requests["sdk/data/query"]
        self.assertEqual("Bearer local-test-key", auth)
        self.assertEqual({"id": INVOCATION, "lease": LEASE, "queryName": "site-address",
                          "parameters": {"address": "O'Brien Road"}}, body)
        self.assertEqual({"id": INVOCATION, "lease": LEASE, "output": RESULT}, requests["sdk/complete"][1])

    def test_worker_redacts_rejection_and_never_follows_redirects(self):
        for status in (403, 307):
            with self.subTest(status=status):
                requests = self.run_worker(status)
                self.assertEqual({"id": INVOCATION, "lease": LEASE,
                                  "error": "The saved query was unavailable for this SDK invocation"},
                                 requests["sdk/complete"][1])

    def test_context_cannot_be_replayed_after_worker_completion(self):
        app = App("feasibility")
        held = []

        @app.job("prepare")
        def prepare(address: str, data: SdkInvocationContext):
            held.append(data)
            return data.query_data("site-address", {"address": address})

        with worker_server() as (url, requests):
            app.serve(url, PROJECT, "local-test-key", once=True)
            with self.assertRaisesRegex(RuntimeError, "no longer active"):
                held[0].query_data("site-address")
            self.assertEqual(1, sum(path.endswith("/sdk/data/query") for path, _, _ in requests))

    def test_local_invocation_rejects_context_even_if_supplied_by_input(self):
        app = App("feasibility")

        @app.job("prepare")
        def prepare(data: SdkInvocationContext):
            self.fail("Local invocation must not call a context-bound handler")

        with self.assertRaisesRegex(RuntimeError, "only available in a connected invocation"):
            asyncio.run(app.invoke("prepare", {"data": {"lease": "untrusted"}}))

    def test_cancellation_before_or_during_a_query_withholds_results(self):
        invocation, caller = CancellationToken(), CancellationToken()
        calls = []

        def query(name, parameters):
            calls.append((name, parameters))
            invocation._event.set()
            return RESULT

        context = SdkInvocationContext(query, invocation)
        caller._event.set()
        with self.assertRaises(asyncio.CancelledError):
            context.query_data("site-address", cancellation=caller)
        self.assertEqual([], calls)
        with self.assertRaises(asyncio.CancelledError):
            context.query_data("site-address")
        self.assertEqual([("site-address", None)], calls)

    def test_queries_reject_http_outside_loopback_before_sending(self):
        app = App("feasibility")
        context = app._invocation_context(
            "http://outside.example", PROJECT, "local-test-key", {"id": INVOCATION, "lease": LEASE}, CancellationToken(),
        )
        with self.assertRaisesRegex(RuntimeError, "require HTTPS"):
            context.query_data("site-address")

    def test_invalid_parameters_are_rejected_before_transport(self):
        context = SdkInvocationContext(lambda *_: self.fail("Unexpected HTTP request"), CancellationToken())
        for parameters in ({"x": []}, {"Mixed": 1, "mixed": 2}, {"bad name": 1}, {"x": float("inf")}, {"x": "x" * 4097}):
            with self.subTest(parameters=parameters):
                with self.assertRaisesRegex(ValueError, "uniquely named scalar"):
                    context.query_data("site-address", parameters)
        with self.assertRaisesRegex(ValueError, "saved query name"):
            context.query_data(" ")


if __name__ == "__main__":
    unittest.main()

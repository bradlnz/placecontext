import asyncio
import json
from pathlib import Path
import re
import subprocess
import sys
from typing import TypedDict
import unittest

from placecontext import App, CancellationToken, PlaceContextEvent, SdkInvocationContext
from test_sdk_data import PROJECT, worker_server


class ReportInput(TypedDict, total=False):
    details: dict[str, list[str]]


class PlaceContextEventTests(unittest.TestCase):
    def test_named_inputs_and_defaults_coexist_with_whole_object(self):
        app = App("payloads")

        @app.job("prepare")
        def prepare(
            raw: PlaceContextEvent[dict[str, object]], cancellation: CancellationToken, region: str = "Queensland",
            profile: dict = {"level": "standard", "currency": "AUD"}, page: int = 1,
        ):
            self.assertIsInstance(raw, PlaceContextEvent)
            self.assertIsInstance(cancellation, CancellationToken)
            self.assertIsNone(region)
            self.assertEqual({"currency": "NZD"}, profile)
            self.assertEqual(1, page)
            return raw.data

        manifest = app.manifest()["jobs"][0]
        self.assertEqual(["region", "profile", "page"], [param["name"] for param in manifest["parameters"]])
        self.assertEqual(["region", "profile", "page"], list(manifest["defaults"]))
        payload = {"region": None, "profile": {"currency": "NZD"}, "raw": "not an injected wrapper",
                   "cancellation": False, "details": {"tags": ["housing"]}}
        self.assertEqual(dict(payload, page=1), asyncio.run(app.invoke("prepare", payload)))

    def test_nested_values_are_defensive_and_empty_input_is_supported(self):
        app = App("payloads")

        @app.job("echo")
        def echo(raw: PlaceContextEvent[ReportInput], details: dict):
            first = raw.data
            first["details"]["tags"].append("changed")
            details["tags"].append("changed separately")
            return raw.data

        @app.job("empty")
        async def empty(raw: PlaceContextEvent):
            return raw.data

        payload = {"details": {"tags": ["original"]}}
        self.assertEqual({"details": {"tags": ["original"]}}, asyncio.run(app.invoke("echo", payload)))
        self.assertEqual({}, asyncio.run(app.invoke("empty", {})))

    def test_connected_worker_keeps_all_input_and_scoped_context(self):
        app = App("feasibility")

        @app.job("prepare")
        def prepare(raw: PlaceContextEvent[dict[str, object]], data: SdkInvocationContext, address: str):
            return {
                "payload": raw.data,
                "query": data.query_data("site-address", {"address": address}),
            }

        with worker_server() as (url, requests):
            app.serve(url, PROJECT, "local-test-key", once=True)
            payloads = {path.split(f"/{PROJECT}/", 1)[1]: body for path, _, body in requests}

        arguments = payloads["code/sync?overwrite=false"]["jobs"][0]["parameters"]
        self.assertEqual(["address"], [param["name"] for param in arguments])
        output = payloads["sdk/complete"]["output"]
        self.assertEqual({"address": "O'Brien Road", "data": {"lease": "untrusted"}}, output["payload"])
        self.assertEqual([["O'Brien Road", None]], output["query"]["rows"])

    def test_readme_example_runs_through_the_local_cli(self):
        readme = Path(__file__).resolve().parents[1] / "README.md"
        section = readme.read_text(encoding="utf-8").split("## Read the function event", 1)[1]
        snippet = re.search(r"```python\n(.*?)```", section, re.S).group(1)
        output = subprocess.check_output(
            [sys.executable, "-c", snippet, "invoke", "summarise"],
            input='{"details":{"address":"12 Main Street"}}', text=True,
        )
        self.assertEqual({"region": "Queensland", "details": {"address": "12 Main Street"}}, json.loads(output))


if __name__ == "__main__":
    unittest.main()

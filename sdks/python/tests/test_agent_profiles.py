import json
from pathlib import Path
import re
import subprocess
import sys
import unittest
from unittest.mock import patch

from placecontext import App, Config


CONNECTION = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"


class AgentProfilesTest(unittest.TestCase):
    def test_manifest_api_and_sync_include_profile_and_stable_step_keys(self):
        app = App("reports", Config("https://example.test", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "test-only"))
        workflows = ["reports"]
        app.agent_profile("reviewer", children=("researcher",))
        app.agent_profile(
            "researcher", name="Research agent", instructions="Find relevant reports.",
            parent="reviewer", model_connection_id=CONNECTION, model="test",
            workflow_access="run", workflow_keys=workflows, table_access="read",
            source_access="read", artifact_access="read", mcp_connection_ids=(CONNECTION,),
            source_capabilities=("search",),
        )
        workflows.clear()

        @app.workflow("reports")
        class Reports:
            @app.step("look", next_step="summarise")
            @app.agent(instructions="Find the report.", response_field="report", agent_key="researcher")
            def look():
                pass

            @app.step("summarise", delay_seconds=1)
            @app.agent_task(instructions="Summarise the report.", response_field="summary",
                            connection_id=CONNECTION, model="test", agent_key="researcher")
            def summarise():
                pass

        manifest = app.manifest()
        reviewer, researcher = manifest["agents"]
        self.assertEqual(7, manifest["version"])
        self.assertEqual("none", reviewer["workflowAccess"])
        self.assertEqual([], reviewer["mcpConnectionIds"])
        self.assertIsNone(reviewer["parentKey"])
        self.assertEqual({
            "key": "researcher", "name": "Research agent", "instructions": "Find relevant reports.",
            "parentKey": "reviewer", "modelConnectionId": CONNECTION, "model": "test",
            "workflowAccess": "run", "tableAccess": "read", "sourceAccess": "read", "artifactAccess": "read",
            "workflowKeys": ["reports"], "mcpConnectionIds": [CONNECTION], "sourceCapabilities": ["search"],
        }, researcher)
        steps = manifest["workflows"][0]["steps"]
        self.assertEqual(["researcher", "researcher"], [step["agentKey"] for step in steps])
        self.assertEqual("summarise", steps[0]["nextStep"])
        self.assertEqual(1, steps[1]["delaySeconds"])
        self.assertTrue(all(step["agentId"] is None for step in steps))
        with patch.object(app, "_post", return_value={"ok": True}) as post:
            self.assertEqual({"ok": True}, app.sync())
            post.assert_called_once_with(
                app.config.endpoint, app.config.project_id, app.config.api_key, "code/sync?overwrite=false", manifest,
            )
        researcher["workflowKeys"].clear()
        self.assertEqual(["reports"], app.manifest()["agents"][1]["workflowKeys"])

    def test_legacy_manifest_does_not_add_agents_or_agent_key(self):
        app = App("reports")

        @app.workflow("reports")
        class Reports:
            @app.step(1)
            @app.agent(instructions="Review", response_field="result", agent_id=CONNECTION)
            def review():
                pass

        self.assertEqual(1, app.manifest()["version"])
        self.assertNotIn("agents", app.manifest())
        self.assertNotIn("agentKey", app.manifest()["workflows"][0]["steps"][0])

    def test_rejects_invalid_hierarchies(self):
        for definitions, error in (
            ((("worker", {"parent": "missing"}),), "declared in this package"),
            ((("worker", {"parent": "worker"}),), "cannot contain cycles"),
            ((("a", {"parent": "b"}), ("b", {"parent": "a"})), "cannot contain cycles"),
            ((("a", {"children": ("worker",)}), ("b", {}), ("worker", {"parent": "b"})), "Conflicting parents"),
        ):
            with self.subTest(definitions=definitions):
                app = App("reports")
                for key, options in definitions:
                    app.agent_profile(key, **options)
                with self.assertRaisesRegex(ValueError, error):
                    app.manifest()

    def test_rejects_invalid_agent_references(self):
        for options in ({"agent_key": "missing"}, {"agent_key": "reviewer", "provider": "external"},
                        {"agent_key": "reviewer", "agent_id": CONNECTION}):
            with self.subTest(options=options):
                app = App("reports")
                app.agent_profile("reviewer")

                @app.workflow("reports")
                class Reports:
                    @app.step(1)
                    @app.agent(instructions="Review", response_field="result", **options)
                    def review():
                        pass

                with self.assertRaisesRegex(ValueError, "agent_key requires"):
                    app.manifest()

    def test_rejects_workflow_allowlists_without_correct_declarations(self):
        for keys, access in ((("no-such-workflow",), "run"), (("reports",), "none"),
                             (("reports", "reports"), "run")):
            with self.subTest(keys=keys, access=access):
                app = App("reports")
                app.agent_profile("reviewer", workflow_keys=keys, workflow_access=access)

                @app.workflow("reports")
                class Reports:
                    @app.step(1)
                    @app.human(instructions="Review", response_field="result")
                    def review():
                        pass

                with self.assertRaisesRegex(ValueError, "unique workflows"):
                    app.manifest()

    def test_rejects_duplicate_invalid_or_excess_profile_keys(self):
        app = App("reports")
        app.agent_profile("reviewer")
        with self.assertRaisesRegex(ValueError, "Duplicate agent profile"):
            app.agent_profile("reviewer")
        with self.assertRaisesRegex(ValueError, "must start with a letter"):
            app.agent_profile("invalid key")
        for i in range(32):
            app.agent_profile(f"profile-{i}")
        with self.assertRaisesRegex(ValueError, "up to 32"):
            app.manifest()

    def test_readme_snippet_runs_through_the_manifest_cli(self):
        readme = Path(__file__).resolve().parents[1] / "README.md"
        section = readme.read_text(encoding="utf-8").split("## Define project agents", 1)[1]
        snippet = re.search(r"```python\n(.*?)```", section, re.S).group(1)
        output = subprocess.check_output([sys.executable, "-c", snippet, "manifest"], text=True)
        manifest = json.loads(output)
        self.assertEqual(7, manifest["version"])
        self.assertEqual("reviewer", manifest["agents"][1]["parentKey"])
        self.assertEqual(["reports"], manifest["agents"][1]["workflowKeys"])
        self.assertEqual("researcher", manifest["workflows"][0]["steps"][0]["agentKey"])


if __name__ == "__main__":
    unittest.main()

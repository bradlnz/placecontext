import unittest

from placecontext import AgentStepMcp, App


MODEL = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
AGENT = "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
MCP = "cccccccc-cccc-cccc-cccc-cccccccccccc"


def declare_task(app, step_key="review", **options):
    @app.workflow("reports")
    class Reports:
        @app.step(step_key)
        @app.agent_task(instructions="Review report.", response_field="review", connection_id=MODEL,
                        model="test", **options)
        def review():
            pass


class StepMcpTests(unittest.TestCase):
    def test_binding_advances_to_v6_and_emits_only_restrictions(self):
        app = App("reports")
        tools = ["lookup", "read.report"]
        declare_task(app, agent_id=AGENT, mcp=AgentStepMcp(MCP, tools))
        app.queue("inbox", workflow="reports")
        tools.append("not-allowed")
        manifest = app.manifest()
        self.assertEqual(6, manifest["version"])
        self.assertEqual("inbox", manifest["queues"][0]["key"])
        binding = manifest["workflows"][0]["steps"][0]["mcp"]
        self.assertEqual({"connectionId": MCP, "tools": ["lookup", "read.report"]}, binding)
        binding["tools"].append("not-allowed")
        self.assertEqual(["lookup", "read.report"], app.manifest()["workflows"][0]["steps"][0]["mcp"]["tools"])

    def test_binding_preserves_legacy_without_mcp_and_v7_with_profile(self):
        app = App("reports")
        declare_task(app, agent_id=AGENT)
        self.assertEqual(2, app.manifest()["version"])
        self.assertNotIn("mcp", app.manifest()["workflows"][0]["steps"][0])
        app = App("reports")
        app.agent_profile("reviewer", mcp_connection_ids=[MCP.upper()])
        declare_task(app, agent_key="reviewer", mcp=AgentStepMcp(MCP, ["lookup"]))
        manifest = app.manifest()
        self.assertEqual(7, manifest["version"])
        self.assertEqual([MCP.upper()], manifest["agents"][0]["mcpConnectionIds"])

    def test_task_must_be_named_and_use_an_agent_with_access(self):
        binding = AgentStepMcp(MCP, ["lookup"])
        for step_key, options in ((1, {"agent_id": AGENT}), ("review", {}), ("review", {"agent_id": MODEL.replace("a", "0")})):
            with self.subTest(step_key=step_key, options=options):
                app = App("reports")
                declare_task(app, step_key, mcp=binding, **options)
                with self.assertRaisesRegex(ValueError, "named agent task with a configured agent"):
                    app.manifest()
        app = App("reports")
        app.agent_profile("reviewer")
        declare_task(app, agent_key="reviewer", mcp=binding)
        with self.assertRaisesRegex(ValueError, "must be assigned"):
            app.manifest()

    def test_binding_rejects_invalid_connections_and_tools(self):
        for connection in ("invalid", "00000000-0000-0000-0000-000000000000"):
            with self.assertRaisesRegex(ValueError, "configured MCP connection"):
                AgentStepMcp(connection, ["lookup"])
        for tools in ([], ["*"], ["a", "a"], ["a b"], ["a" * 201], "lookup", list(map(str, range(33)))):
            with self.subTest(tools=tools):
                with self.assertRaisesRegex(ValueError, "distinct literal MCP tool"):
                    AgentStepMcp(MCP, tools)

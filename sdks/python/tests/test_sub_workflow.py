import unittest

from placecontext import App


def declare_parent(app, child, placement="review"):
    @app.workflow("orders")
    class Orders:
        @app.step(placement)
        @app.sub_workflow(child, key="run-review")
        def review():
            pass


class SubWorkflowTests(unittest.TestCase):
    def test_nested_manifest_uses_v8_with_queue_and_agent(self):
        app = App("orders")
        declare_parent(app, "review-order")

        @app.workflow("review-order")
        class Review:
            @app.step("score")
            @app.job("score-order")
            def score():
                return {}

        app.agent_profile("reviewer")
        app.queue("inbox", workflow="orders")
        manifest = app.manifest()
        self.assertEqual(8, manifest["version"])
        self.assertEqual("reviewer", manifest["agents"][0]["key"])
        self.assertEqual("orders", manifest["queues"][0]["workflow"])
        self.assertEqual(
            {"type": "subWorkflow", "childWorkflow": "review-order", "when": None, "key": "review", "nextStep": "$end"},
            manifest["workflows"][0]["steps"][0],
        )
        self.assertEqual(["score-order"], [job["key"] for job in manifest["jobs"]])

    def test_requires_a_valid_same_package_child_and_named_placement(self):
        app = App("orders")
        with self.assertRaisesRegex(ValueError, "child workflow key"):
            app.sub_workflow("elsewhere/child")
        declare_parent(app, "missing", placement=1)
        with self.assertRaisesRegex(ValueError, "named step"):
            app.manifest()
        app = App("orders")
        declare_parent(app, "missing")
        with self.assertRaisesRegex(ValueError, "declared in this package"):
            app.manifest()

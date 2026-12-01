import json
from pathlib import Path
import re
import subprocess
import sys
import unittest
from unittest.mock import patch

from placecontext import App, Config


def declare_workflow(app):
    @app.workflow("review")
    class Review:
        @app.step("prepare", response_timeout_seconds=60)
        @app.human(instructions="Review the site.", response_field="approved")
        def prepare():
            pass


class QueueTests(unittest.TestCase):
    def test_syncs_server_wire_defaults_and_preserves_named_response_timeout(self):
        app = App("feasibility", Config("https://example.test", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "test-only"))
        declare_workflow(app)
        self.assertEqual(4, app.manifest()["version"])
        self.assertNotIn("queues", app.manifest())
        app.queue("site-reviews", workflow="review")
        manifest = app.manifest()
        self.assertEqual(5, manifest["version"])
        self.assertEqual(60, manifest["workflows"][0]["steps"][0]["responseTimeoutSeconds"])
        self.assertEqual([{
            "key": "site-reviews", "name": "site-reviews", "workflow": "review", "enabled": False,
            "messageTtlSeconds": 86_400, "receiptRetentionDays": 30, "maxAttempts": 3,
            "retryDelaySeconds": 3, "deliveryDelaySeconds": 0,
        }], manifest["queues"])
        with patch.object(app, "_post", return_value={"ok": True}) as post:
            self.assertEqual({"ok": True}, app.sync())
            post.assert_called_once_with(
                app.config.endpoint, app.config.project_id, app.config.api_key, "code/sync?overwrite=false", manifest,
            )
        manifest["queues"][0]["enabled"] = True
        self.assertFalse(app.manifest()["queues"][0]["enabled"])

    def test_queue_options_compose_with_v7_agent_profiles(self):
        app = App("feasibility")
        declare_workflow(app)
        app.agent_profile("reviewer")
        app.queue("site-reviews", workflow="review", name=" Intake ", enabled=True, message_ttl_seconds=604_800,
                  receipt_retention_days=365, max_attempts=10, retry_delay_seconds=86_400, delivery_delay_seconds=604_800)
        manifest = app.manifest()
        self.assertEqual(7, manifest["version"])
        self.assertEqual("reviewer", manifest["agents"][0]["key"])
        self.assertEqual([{
            "key": "site-reviews", "name": "Intake", "workflow": "review", "enabled": True,
            "messageTtlSeconds": 604_800, "receiptRetentionDays": 365, "maxAttempts": 10,
            "retryDelaySeconds": 86_400, "deliveryDelaySeconds": 604_800,
        }], manifest["queues"])

    def test_validation_rejects_invalid_duplicate_and_unbound_queues(self):
        app = App("feasibility")
        for settings, message in (
            ({"key": "bad key"}, "Queue keys"),
            ({"workflow": ""}, "valid workflow key"),
            ({"name": " "}, "1–120 characters"),
            ({"name": "😀" * 61}, "1–120 characters"),
            ({"enabled": 1}, "boolean"),
            ({"message_ttl_seconds": 0}, "message_ttl_seconds"),
            ({"message_ttl_seconds": 604_801}, "message_ttl_seconds"),
            ({"receipt_retention_days": 366}, "receipt_retention_days"),
            ({"max_attempts": True}, "max_attempts"),
            ({"max_attempts": 11}, "max_attempts"),
            ({"retry_delay_seconds": 0}, "retry_delay_seconds"),
            ({"delivery_delay_seconds": -1}, "delivery_delay_seconds"),
        ):
            with self.subTest(settings=settings):
                with self.assertRaisesRegex(ValueError, message):
                    app.queue(**(dict(key="intake", workflow="review") | settings))
        app.queue("intake", workflow="review")
        with self.assertRaisesRegex(ValueError, "Duplicate queue:"):
            app.queue("intake", workflow="review")
        with self.assertRaisesRegex(ValueError, "Duplicate queue name"):
            app.queue("other", workflow="review", name=" Intake ")
        with self.assertRaisesRegex(ValueError, "target a workflow declared in this package"):
            app.manifest()
        declare_workflow(app)
        self.assertEqual(5, app.manifest()["version"])
        for i in range(99):
            app.queue(f"queue-{i}", workflow="review")
        with self.assertRaisesRegex(ValueError, "up to 100"):
            app.queue("too-many", workflow="review")

    def test_readme_snippet_runs_through_the_manifest_cli(self):
        readme = Path(__file__).resolve().parents[1] / "README.md"
        section = readme.read_text(encoding="utf-8").split("## Define a workflow queue", 1)[1]
        snippet = re.search(r"```python\n(.*?)```", section, re.S).group(1)
        output = subprocess.check_output([sys.executable, "-c", snippet, "manifest"], text=True)
        manifest = json.loads(output)
        self.assertEqual(5, manifest["version"])
        self.assertEqual("review", manifest["queues"][0]["workflow"])
        self.assertFalse(manifest["queues"][0]["enabled"])


if __name__ == "__main__":
    unittest.main()

import importlib.util
from pathlib import Path
import os
import subprocess
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("auto_release", Path(__file__).resolve().parents[1] / "auto-release.py")
automation = importlib.util.module_from_spec(spec)
spec.loader.exec_module(automation)
BEFORE = "1" * 40
HEAD = "2" * 40
TAG = "sdk-python-v0.3.0"


class AutoReleaseTests(unittest.TestCase):
	def test_manifest_name_version_validation(self):
		self.assertEqual(automation.manifest_version("python", '[project]\nname="placecontext"\nversion="0.3.0"'), "0.3.0")
		self.assertEqual(automation.manifest_version("ruby", 'spec.name = "placecontext"\nspec.version = "0.3.0"'), "0.3.0")
		self.assertEqual(automation.manifest_version("dotnet", "<Project><PropertyGroup><PackageId>PlaceContext.Sdk</PackageId><Version>0.3.0</Version></PropertyGroup></Project>"), "0.3.0")
		with self.assertRaises(ValueError):
			automation.manifest_version("ruby", 'spec.name = "other"\nspec.version = "0.3.0"')

	@patch.dict(os.environ, {"GITHUB_EVENT_NAME": "push"})
	@patch.object(automation, "require_main_commit")
	def test_plan_unchanged_and_exact_changed_version(self, require_main):
		with patch.object(automation, "read_version", return_value="0.2.0"):
			self.assertEqual(automation.plan({"before": BEFORE}, HEAD), [])
		def read(sdk, sha):
			return "0.3.0" if sdk == "python" and sha == HEAD else "0.2.0"
		with patch.object(automation, "read_version", side_effect=read):
			self.assertEqual(automation.plan({"before": BEFORE}, HEAD), [
				{"sdk": "python", "tag": TAG, "sha": HEAD, "workflow": "sdk-pypi-publish.yml"},
			])

	@patch.dict(os.environ, {"GITHUB_EVENT_NAME": "workflow_dispatch"})
	@patch.object(automation, "require_main_commit")
	@patch.object(automation, "read_version", return_value="0.2.0")
	def test_original_commit_only_for_first_release(self, read, require_main):
		for sdk in ("python", "ruby"):
			plan = automation.plan({"inputs": {"sdk": sdk, "version": "0.2.0"}}, HEAD)
			self.assertEqual(plan[0]["sha"], automation.BOOTSTRAP_COMMIT)
			with self.assertRaises(ValueError):
				automation.plan({"inputs": {"sdk": sdk, "version": "0.2.0", "commit": HEAD}}, HEAD)
		with self.assertRaises(ValueError):
			automation.plan({"inputs": {"sdk": "dotnet", "version": "0.2.0"}}, HEAD)

	@patch.object(automation, "run")
	@patch.object(automation, "tag_target")
	def test_tag_conflicts_and_recovery(self, target, run):
		target.return_value = HEAD
		self.assertFalse(automation.ensure_tag(TAG, HEAD, manual=False))
		self.assertTrue(automation.ensure_tag(TAG, HEAD, manual=True))
		with self.assertRaises(ValueError):
			automation.ensure_tag(TAG, BEFORE, manual=True)
		run.assert_not_called()
		target.side_effect = [None, HEAD]
		self.assertTrue(automation.ensure_tag(TAG, HEAD, manual=False))
		run.assert_called_once_with("gh", "api", "--method", "POST",
			"repos/bradlnz/placecontext/git/refs", "-f", f"ref=refs/tags/{TAG}", "-f", f"sha={HEAD}")

	@patch.object(automation, "run", side_effect=subprocess.CalledProcessError(1, "gh"))
	@patch.object(automation, "tag_target", return_value=HEAD)
	def test_failed_dispatch_does_not_modify_refs(self, target, run):
		with self.assertRaises(subprocess.CalledProcessError):
			automation.dispatch(TAG, HEAD, "sdk-pypi-publish.yml")
		run.assert_called_once_with("gh", "api", "--method", "POST",
			"repos/bradlnz/placecontext/actions/workflows/sdk-pypi-publish.yml/dispatches",
			"-f", f"ref={TAG}", "-F", "inputs[publish]=true")
		run.reset_mock()
		with self.assertRaises(ValueError):
			automation.dispatch(TAG, BEFORE, "sdk-pypi-publish.yml")
		run.assert_not_called()

	@patch.object(automation, "run", side_effect=subprocess.CalledProcessError(1, "gh", stderr="gh: conflict (HTTP 422)"))
	@patch.object(automation, "tag_target", side_effect=[None, HEAD, None, BEFORE])
	def test_concurrent_tag_creation_rereads_immutable_ref(self, target, run):
		self.assertFalse(automation.ensure_tag(TAG, HEAD, manual=False))
		with self.assertRaisesRegex(ValueError, "created concurrently"):
			automation.ensure_tag(TAG, HEAD, manual=False)
		self.assertEqual(target.call_count, 4)

	@patch.object(automation, "dispatch", side_effect=[subprocess.CalledProcessError(1, "gh"), None])
	@patch.object(automation, "require_main_commit")
	@patch.object(automation, "read_version", return_value="0.3.0")
	def test_dispatch_continues_after_another_sdk_fails(self, read, require_main, dispatch):
		items = [automation.release(sdk, "0.3.0", HEAD) for sdk in ("python", "ruby")]
		with self.assertRaisesRegex(ValueError, TAG):
			automation.execute("dispatch", items, manual=False)
		self.assertEqual(dispatch.call_count, 2)
		dispatch.assert_called_with("sdk-ruby-v0.3.0", HEAD, "sdk-rubygems-publish.yml")

	@patch.object(automation, "ensure_tag")
	@patch.object(automation, "require_main_commit")
	@patch.object(automation, "read_version", return_value="0.3.1")
	@patch.object(automation, "set_output")
	def test_older_automatic_event_does_not_mutate_refs(self, output, read, require_main, ensure_tag):
		automation.execute("tag", [automation.release("python", "0.3.0", HEAD)], manual=False)
		ensure_tag.assert_not_called()
		output.assert_called_once_with("releases", [])

	@patch.dict(os.environ, {"GITHUB_EVENT_NAME": "workflow_dispatch"})
	@patch.object(automation, "read_version", return_value="0.2.0")
	@patch.object(automation, "require_main_commit")
	@patch.object(automation, "run")
	def test_one_off_python_recovery_requires_original_source(self, run, require_main, version):
		run.side_effect = [automation.BOOTSTRAP_COMMIT + "\n", ""]
		event = {"inputs": {"sdk": "python-recovery", "version": "0.2.0"}}
		self.assertEqual(automation.plan(event, HEAD), [automation.python_recovery(HEAD)])
		self.assertEqual(run.call_args.args, ("git", "merge-base", "--is-ancestor", automation.BOOTSTRAP_COMMIT, HEAD))
		for override in ({"commit": BEFORE}, {"version": "0.2.1"}):
			with self.assertRaises(ValueError):
				automation.plan({"inputs": {**event["inputs"], **override}}, HEAD)
		run.side_effect = [BEFORE]
		with self.assertRaisesRegex(ValueError, "unchanged original"):
			automation.plan(event, HEAD)

	@patch.dict(os.environ, {"GITHUB_SHA": HEAD})
	@patch.object(automation, "dispatch")
	@patch.object(automation, "require_main_commit")
	def test_one_off_recovery_not_an_automatic_release(self, require_main, dispatch):
		item = automation.python_recovery(HEAD)
		with self.assertRaises(ValueError):
			automation.execute("dispatch", [item], manual=False)
		with self.assertRaises(ValueError):
			automation.execute("dispatch", [automation.python_recovery(BEFORE)], manual=True)
		dispatch.assert_not_called()
		automation.execute("dispatch", [item], manual=True)
		dispatch.assert_called_once_with(automation.PYTHON_RECOVERY_REF, HEAD, "sdk-pypi-publish.yml")

	@patch.dict(os.environ, {"GITHUB_EVENT_NAME": "workflow_dispatch"})
	@patch.object(automation, "require_main_commit")
	@patch.object(automation, "read_version", return_value="0.1.0")
	def test_rust_bootstrap_is_explicit_and_only_initial_version(self, read, require_main):
		inputs = {"sdk": "rust-bootstrap", "version": "0.1.0"}
		self.assertEqual(automation.plan({"inputs": inputs}, HEAD), [automation.release("rust", "0.1.0", HEAD)])
		for override in ({"commit": BEFORE}, {"version": "0.1.1"}, {"sdk": "rust"}):
			with self.assertRaises(ValueError):
				automation.plan({"inputs": {**inputs, **override}}, HEAD)

	@patch.object(automation, "run")
	@patch.object(automation, "tag_target", return_value=HEAD)
	def test_only_initial_rust_dispatch_adds_bootstrap_input(self, target, run):
		workflow = "sdk-rust-publish.yml"
		automation.dispatch("sdk-rust-v0.1.0", HEAD, workflow)
		self.assertEqual(run.call_args.args[-4:], ("-F", "inputs[publish]=true", "-F", "inputs[bootstrap]=true"))
		automation.dispatch("sdk-rust-v0.1.1", HEAD, workflow)
		self.assertEqual(run.call_args.args[-2:], ("-F", "inputs[publish]=true"))
		self.assertNotIn("inputs[bootstrap]=true", run.call_args.args)

	@patch.dict(os.environ, {"GITHUB_EVENT_NAME": "push"})
	@patch.object(automation, "require_main_commit")
	def test_rust_stable_bump_is_a_normal_release(self, require_main):
		def read(sdk, sha):
			return "0.1.1" if sdk == "rust" and sha == HEAD else "0.1.0"
		with patch.object(automation, "read_version", side_effect=read):
			self.assertEqual(automation.plan({"before": BEFORE}, HEAD), [automation.release("rust", "0.1.1", HEAD)])
		self.assertEqual(automation.manifest_version("rust", '[package]\nname="placecontext-sdk"\nversion="0.1.1"'), "0.1.1")
		with self.assertRaises(ValueError):
			automation.manifest_version("rust", '[package]\nname="different"\nversion="0.1.1"')


if __name__ == "__main__":
	unittest.main()

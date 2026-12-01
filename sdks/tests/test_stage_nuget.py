"""Unit tests for the version/tag gate used in the public SDK release pipeline."""
import importlib.util
from pathlib import Path
import unittest


STAGE_PATH = Path(__file__).resolve().parents[1] / "stage-nuget.py"
SPEC = importlib.util.spec_from_file_location("stage_nuget", STAGE_PATH)
STAGE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(STAGE)


class ReleaseTagTests(unittest.TestCase):
	def test_accepts_exact_future_sdk_version(self):
		self.assertEqual("0.2.1", STAGE.validate_release_tag("sdk-dotnet-v0.2.1", "0.2.1"))
		self.assertEqual("10.2.1", STAGE.validate_release_tag("sdk-dotnet-v10.2.1", "10.2.1"))

	def test_rejects_server_tag_prerelease_and_noncanonical_tags(self):
		for tag in ("v0.2.1", "sdk-dotnet-v0.2.1-rc.1", "sdk-dotnet-v00.2.1", "sdk-dotnet-v0.2.1\nkey=value"):
			with self.subTest(tag=tag):
				with self.assertRaisesRegex(SystemExit, "Expected an SDK release tag"):
					STAGE.validate_release_tag(tag, "0.2.1")

	def test_rejects_a_valid_tag_on_the_wrong_package_version(self):
		with self.assertRaisesRegex(SystemExit, "does not match"):
			STAGE.validate_release_tag("sdk-dotnet-v0.2.1", "0.2.0")

	def test_does_not_republish_manual_release_or_prior_versions(self):
		for version in ("0.2.0", "0.1.99"):
			with self.subTest(version=version):
				with self.assertRaisesRegex(SystemExit, "after the manually published SDK 0.2.0"):
					STAGE.validate_release_tag(f"sdk-dotnet-v{version}", version)


if __name__ == "__main__":
	unittest.main()

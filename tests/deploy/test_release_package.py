import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]


class ReleasePackageTests(unittest.TestCase):
    def test_bundle_keeps_runtime_image_and_excludes_removed_ai_worker(self):
        image = "ghcr.io/bradlnz/placecontext@sha256:" + "a" * 64
        with tempfile.TemporaryDirectory() as output:
            subprocess.run(
                ["bash", str(ROOT / "deploy/release/package.sh"), "--version", "test",
                 "--image", image, "--output", output],
                check=True, capture_output=True, text=True,
            )
            release = Path(output) / "releases/test"
            archive = release / "placecontext-deploy.tar.gz"
            checksum = (release / "SHA256SUMS").read_text().split()[0]
            self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), checksum)
            with tarfile.open(archive) as bundle:
                names = bundle.getnames()
                self.assertFalse(any("local-ai" in name for name in names))
                self.assertIn("placecontext-deploy/pqc/Caddyfile", names)
                self.assertIn("placecontext-deploy/pqc/README.md", names)
                self.assertTrue(bundle.getmember("placecontext-deploy/pqc/check-tls.sh").mode & 0o111)
                runtime = bundle.extractfile("placecontext-deploy/RUNTIME_IMAGE")
                self.assertEqual(runtime.read().decode().strip(), image)
                installer = bundle.extractfile("placecontext-deploy/install.sh").read().decode()
                self.assertIn('$ROOT/RUNTIME_IMAGE', installer)
                self.assertNotIn("start_worker", installer)
                postgres = bundle.extractfile("placecontext-deploy/k3s/postgres.yaml").read().decode()
                self.assertRegex(postgres, r"image: pgvector/pgvector:pg16@sha256:[0-9a-f]{64}\b")
                subprocess.run(["bash", "-n"], input=installer, text=True, check=True)
                targets = ("linux/amd64", "linux/arm64", "darwin/amd64", "darwin/arm64")
                expected = {f"placecontext-deploy/cli/{target}/placecontext" for target in targets}
                self.assertEqual(expected, {name for name in names if name.endswith("/placecontext")})
                for name in expected:
                    self.assertEqual(bundle.getmember(name).mode & 0o111, 0o111)

            download = Path(output) / "download" / "vtest"
            download.parent.mkdir()
            shutil.copytree(release, download)
            destination = Path(output) / "client with spaces"
            cli = destination / "bin" / "placecontext"
            env = dict(os.environ, PLACECONTEXT_BASE_URL=Path(output).as_uri(), PLACECONTEXT_FROM_BUNDLE="0")
            options = ["bash", str(ROOT / "install.sh"), "--cli-only", "--version", "test",
                       "--install-dir", str(destination)]
            first = subprocess.run(options, env=env, capture_output=True, text=True)
            self.assertEqual(first.returncode, 0, first.stdout + first.stderr)
            self.assertIn("release verified", first.stdout)
            self.assertFalse((destination / "k3s").exists())
            self.assertFalse((destination / "state").exists())
            original = cli.read_bytes()
            help_result = subprocess.run([str(cli), "--help"], check=True, capture_output=True, text=True)
            self.assertIn("jobs push", help_result.stdout)
            setup = subprocess.run(
                [str(cli), "setup"], input="\n\n\n", check=True, capture_output=True, text=True,
            )
            self.assertIn("database: bundled-postgresql", setup.stdout)
            self.assertIn("bash ./install.sh --port 7700", setup.stdout)
            self.assertFalse((destination / "k3s").exists())

            cli.write_text("old CLI; replace on upgrade")
            upgraded = subprocess.run(options, env=env, capture_output=True, text=True)
            self.assertEqual(upgraded.returncode, 0, upgraded.stdout + upgraded.stderr)
            self.assertEqual(cli.read_bytes(), original)

            with (download / archive.name).open("ab") as tampered:
                tampered.write(b"corrupt")
            rejected = subprocess.run(options, env=env, capture_output=True, text=True)
            self.assertNotEqual(rejected.returncode, 0)
            self.assertIn("checksum verification failed", rejected.stderr)
            self.assertEqual(cli.read_bytes(), original)

    def test_removed_ai_install_options_fail_before_any_provisioning(self):
        installer = ROOT / "deploy/release/install.sh"
        for option in ("--ai", "--ai-shard"):
            with self.subTest(option=option):
                result = subprocess.run(["bash", str(installer), option], capture_output=True, text=True)
                self.assertEqual(result.returncode, 2)
                self.assertIn("Unknown option", result.stderr)
        result = subprocess.run(["bash", str(installer), "--no-ai", "--help"], capture_output=True, text=True)
        self.assertEqual(result.returncode, 0)


if __name__ == "__main__":
    unittest.main()

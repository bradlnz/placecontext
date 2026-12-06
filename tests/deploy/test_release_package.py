import hashlib
import os
import platform
from pathlib import Path
import shutil
import shlex
import subprocess
import tarfile
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]


class ReleasePackageTests(unittest.TestCase):
    def test_bundle_keeps_runtime_image_and_excludes_removed_ai_worker(self):
        image = "ghcr.io/bradlnz/placecontext@sha256:" + "a" * 64
        with tempfile.TemporaryDirectory() as output:
            host = Path(output) / "published host"
            host.mkdir()
            (host / "wwwroot").mkdir()
            (host / "PlaceContext.Host.dll").write_text("fixture host")
            (host / "PlaceContext.Host.runtimeconfig.json").write_text("{}")
            subprocess.run(
                ["bash", str(ROOT / "deploy/release/package.sh"), "--version", "test",
                 "--image", image, "--output", output, "--native-host", str(host)],
                check=True, capture_output=True, text=True,
            )
            release = Path(output) / "releases/test"
            archive = release / "placecontext-deploy.tar.gz"
            checksum = (release / "SHA256SUMS").read_text().split()[0]
            self.assertEqual(hashlib.sha256(archive.read_bytes()).hexdigest(), checksum)
            with tarfile.open(archive) as bundle:
                names = bundle.getnames()
                self.assertFalse(any("local-ai" in name for name in names))
                self.assertIn("placecontext-deploy/internal-data-tls.md", names)
                self.assertIn("placecontext-deploy/internal-http-tls.md", names)
                self.assertIn("placecontext-deploy/k3s/internal-http-tls/kustomization.yaml", names)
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
                [str(cli), "setup"], input="\n\n\nno\n", check=True, capture_output=True, text=True,
            )
            self.assertIn("Database: bundled-postgresql", setup.stdout)
            self.assertIn("No installer was started.", setup.stdout)
            self.assertFalse((destination / "k3s").exists())

            old_cli = cli.with_name("old-placecontext")
            old_cli.write_text("old CLI; replace on upgrade")
            old_cli.replace(cli)
            upgraded = subprocess.run(options, env=env, capture_output=True, text=True)
            self.assertEqual(upgraded.returncode, 0, upgraded.stdout + upgraded.stderr)
            self.assertEqual(cli.read_bytes(), original)

            self.check_native_release(output, env, release, download)

            with (download / archive.name).open("ab") as tampered:
                tampered.write(b"corrupt")
            rejected = subprocess.run(options, env=env, capture_output=True, text=True)
            self.assertNotEqual(rejected.returncode, 0)
            self.assertIn("checksum verification failed", rejected.stderr)
            self.assertEqual(cli.read_bytes(), original)

    def check_native_release(self, output, env, release, download):
        asset = "placecontext-native.tar.gz"
        archive = release / asset
        with tarfile.open(archive) as bundle:
            self.assertIn("placecontext-deploy/host/PlaceContext.Host.dll", bundle.getnames())
            self.assertNotIn("placecontext-deploy/k3s", bundle.getnames())

        destination = Path(output) / "native install"
        installed = destination / "native/test"
        options = ["bash", "-s", "--", "--native", "--version", "test", "--port", "17702",
                   "--install-dir", str(destination)]
        installer = (ROOT / "deploy/release/install.sh").read_text()

        def install(*extra):
            return subprocess.run(options + list(extra), input=installer, env=env,
                                  capture_output=True, text=True)

        invalid = install("--cli-only")
        self.assertNotEqual(invalid.returncode, 0)
        self.assertIn("cannot be combined", invalid.stderr)
        self.assertFalse(destination.exists())

        if platform.system() != "Linux":
            result = install()
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("support Linux only", result.stderr)
            return

        original_sums = (download / "SHA256SUMS").read_text()
        (download / "SHA256SUMS").write_text(original_sums.splitlines()[0] + "\n")
        unsupported = install()
        self.assertNotEqual(unsupported.returncode, 0)
        self.assertIn("does not include a native installer", unsupported.stderr)
        (download / "SHA256SUMS").write_text(original_sums)

        with (download / asset).open("ab") as tampered:
            tampered.write(b"corrupt")
        rejected = install()
        self.assertNotEqual(rejected.returncode, 0)
        self.assertIn("checksum verification failed", rejected.stderr)
        self.assertFalse(destination.exists())

        shutil.copyfile(archive, download / asset)
        result = install()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual((installed / "PORT").read_text().strip(), "17702")
        self.assertFalse((destination / "k3s").exists())
        self.assertTrue(os.access(installed / "start.sh", os.X_OK))
        subprocess.run([str(installed / "bin/placecontext"), "--help"],
                       check=True, capture_output=True, text=True)

        repeated = install("--port", "17703")
        self.assertNotEqual(repeated.returncode, 0)
        self.assertIn("already exists", repeated.stderr)
        self.assertEqual((installed / "PORT").read_text().strip(), "17702")

        self.check_cli_native_install(output, env, installed / "bin/placecontext")

    def check_cli_native_install(self, output, env, cli):
        # Serve the official script entry point locally; the script still downloads
        # and validates the actual native release archive through its normal path.
        shim_bin = Path(output) / "fixture-bin"
        shim_bin.mkdir()
        curl = shim_bin / "curl"
        installer = Path(output) / "install.sh"
        curl.write_text(
            "#!/usr/bin/env bash\n"
            "[[ \"${@: -1}\" == https://get.placecontext.io/install.sh ]] || exit 1\n"
            "[[ \"${@: -3:1}\" == --output ]] || exit 1\n"
            f"cp -- {shlex.quote(str(installer))} \"${{@: -2:1}}\"\n"
        )
        curl.chmod(0o755)
        cli_env = dict(env, PATH=str(shim_bin) + os.pathsep + env["PATH"])
        cli_destination = Path(output) / "client; native with spaces"
        command = [str(cli), "install", "--native", "--confirm", "--install-dir", str(cli_destination)]
        bad_port = subprocess.run(command + ["--port", "80"], env=cli_env,
                                  capture_output=True, text=True)
        self.assertNotEqual(bad_port.returncode, 0)
        self.assertIn("port must be between", bad_port.stderr)
        self.assertFalse(cli_destination.exists())

        result = subprocess.run(command + ["--port", "17811", "--version", "v0.1.99"],
                                env=cli_env, capture_output=True, text=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("native installer did not complete", result.stderr)
        self.assertFalse(cli_destination.exists())

        # Use the latest route to retain the version within the actual test archive.
        latest = Path(output) / "latest/download"
        latest.parent.mkdir(exist_ok=True)
        shutil.copytree(Path(output) / "releases/test", latest)
        result = subprocess.run(command + ["--port", "17811"], env=cli_env,
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("PlaceContext native installed", result.stdout)
        self.assertEqual((cli_destination / "native/test/PORT").read_text().strip(), "17811")
        self.assertFalse((cli_destination / "k3s").exists())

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

"""Verify a parent-first nested Orders flow across all six SDKs.

Without a server, compare emitted manifests (with source or installed packages).
With --endpoint and --project, run each packaged worker on a disposable loopback
host. Set PLACECONTEXT_API_KEY and PLACECONTEXT_TEST_MCP_TOKEN from that host.
Set PLACECONTEXT_TEST_PSQL and standard libpq settings to check the child run trace.
"""
import argparse
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import xml.sax.saxutils

from queue_manifest_parity import SDKS, put

SOURCES = {
	"dotnet": '''
using PlaceContext.Sdk;
await new PlaceContextApp("nested-dotnet").Register<Orders>().Register<Check>().RunAsync(args);

[Workflow("orders")]
class Orders {
	[SubWorkflow("run-check", "review-details"), Step("nested", NextStep = "approve")]
	public static void Child() { }
	[HumanInTheLoop("confirm", "Approve this order?", "approved", ResponseType = "yesNo"), Step("approve", NextStep = "finish")]
	public static void Approve() { }
	[Job("finish"), Step("finish")]
	public static FinalResult Finish(PlaceContextEvent<ApprovalState> input) {
		if (input.Data.CheckedUnits != 7 || input.Data.RequestedUnits != 7 || !input.Data.Approved)
			throw new System.InvalidOperationException("Expected child result and approval.");
		return new(true);
	}
}
public sealed record ApprovalState(int CheckedUnits, int RequestedUnits, bool Approved);
public sealed record CheckResult(int CheckedUnits);
public sealed record FinalResult(bool Complete);

[Workflow("review-details")]
class Check {
	[Job("compute"), Step("compute")]
	public static CheckResult Compute() => new(7);
}
''',
	"java": '''
import io.placecontext.sdk.*;
import java.util.Map;
public class NestedContract {
	public record State(int checkedUnits, int requestedUnits, boolean approved) {}
	@Workflow("orders")
	public static class Orders {
		@SubWorkflow(value="run-check", childWorkflow="review-details") @Step(key="nested", nextStep="approve")
		public static void child() { }
		@HumanInTheLoop(value="confirm", instructions="Approve this order?", responseField="approved", responseType="yesNo")
		@Step(key="approve", nextStep="finish") public static void approve() { }
		@Job("finish") @Step(key="finish")
		public static Map<String, Boolean> finish(PlaceContextEvent<State> input) {
			if (input.data().checkedUnits() != 7 || input.data().requestedUnits() != 7 || !input.data().approved())
				throw new IllegalStateException("Expected child result and approval.");
			return Map.of("complete", true);
		}
	}
	@Workflow("review-details")
	public static class Check {
		@Job("compute") @Step(key="compute")
		public static Map<String, Integer> compute() { return Map.of("checkedUnits", 7); }
	}
	public static void main(String[] args) throws Exception {
		new PlaceContextApp("nested-java").register(Orders.class).register(Check.class).run(args);
	}
}
''',
	"node": '''
const app = new App('nested-node');
class Orders {
	static child = app.subWorkflow('run-check', { childWorkflow: 'review-details', stepKey: 'nested', nextStep: 'approve' });
	static approve = app.human('confirm', { instructions: 'Approve this order?', responseField: 'approved', responseType: 'yesNo', stepKey: 'approve', nextStep: 'finish' });
	static finish = app.job('finish', input => {
		if (input.checkedUnits !== 7 || input.requestedUnits !== 7 || input.approved !== true) throw new Error('Expected child result and approval.');
		return {complete: true};
	}, {stepKey: 'finish'});
}
class Check {
	static compute = app.job('compute', () => ({checkedUnits: 7}), {stepKey: 'compute'});
}
app.workflow('orders', Orders);
app.workflow('review-details', Check);
await app.run();
''',
	"python": '''
from placecontext import App, PlaceContextEvent
app = App("nested-python")
@app.workflow("orders")
class Orders:
	@staticmethod
	@app.step("nested", next_step="approve")
	@app.sub_workflow("review-details", key="run-check")
	def child(): pass

	@staticmethod
	@app.step("approve", next_step="finish")
	@app.human(key="confirm", instructions="Approve this order?", response_field="approved", response_type="yesNo")
	def approve(): pass

	@staticmethod
	@app.step("finish")
	@app.job("finish")
	def finish(event: PlaceContextEvent[dict[str, object]]):
		if event.data["checkedUnits"] != 7 or event.data["requestedUnits"] != 7 or event.data["approved"] is not True:
			raise ValueError("Expected child result and approval.")
		return {"complete": True}

@app.workflow("review-details")
class Check:
	@staticmethod
	@app.step("compute")
	@app.job("compute")
	def compute(): return {"checkedUnits": 7}

app.run()
''',
	"ruby": '''
require 'placecontext'
APP = PlaceContext::App.new('nested-ruby')
class Orders
	Child = APP.sub_workflow('run-check', child_workflow: 'review-details', step_key: 'nested', next_step: 'approve')
	Approve = APP.human('confirm', instructions: 'Approve this order?', response_field: 'approved', response_type: 'yesNo', step_key: 'approve', next_step: 'finish')
	Finish = APP.job('finish', step_key: 'finish') do |event:|
		raise 'Expected child result and approval.' unless event.data['checkedUnits'] == 7 && event.data['requestedUnits'] == 7 && event.data['approved'] == true
		{complete: true}
	end
end
class Check
	Compute = APP.job('compute', step_key: 'compute') { {checkedUnits: 7} }
end
APP.workflow('orders', Orders)
APP.workflow('review-details', Check)
APP.run
''',
	"rust": '''
use placecontext_sdk::{App, Client, Job, ResponseType, Step, Workflow};
use serde_json::json;

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
	let mut app = App::new("nested-rust")?;
	app.register_job(Job::new("compute"), |_| async { Ok(json!({"checkedUnits": 7})) })?;
	app.register_job(Job::new("finish"), |event| async move {
		if event["checkedUnits"] != 7 || event["requestedUnits"] != 7 || event["approved"] != true {
			return Err("Expected child result and approval.".into());
		}
		Ok(json!({"complete": true}))
	})?;
	app.register_workflow(Workflow::new("orders", vec![
		Step::sub_workflow("nested", "review-details").then("approve"),
		Step::human("approve", "Approve this order?", "approved", ResponseType::YesNo).then("finish"),
		Step::job("finish", "finish"),
	]))?;
	app.register_workflow(Workflow::new("review-details", vec![Step::job("compute", "compute")]))?;
	let args: Vec<_> = std::env::args().collect();
	if args[1] == "manifest" {
		println!("{}", app.manifest()?);
		return Ok(());
	}
	let client = Client::new(&args[2], args[3].parse()?, &std::env::var("PLACECONTEXT_API_KEY")?)?;
	if args[1] == "sync" {
		println!("{}", serde_json::to_string(&client.sync(&app, false).await?)?);
	} else {
		client.serve(&app).await?;
	}
	Ok(())
}
''',
}


def run(args, *, env, cwd=None, timeout=360):
	result = subprocess.run(args, env=env, cwd=cwd, capture_output=True, text=True, timeout=timeout)
	if result.returncode:
		raise RuntimeError(f"{Path(args[0]).name} failed: {result.stderr or result.stdout}")
	return result.stdout


def consumer(language, work, packaged):
	env = dict(os.environ)
	source = SOURCES[language]
	def build(*args):
		return run(args, env=env, cwd=work)

	if language == "dotnet":
		dotnet = env.get("DOTNET", "dotnet")
		sdk = SDKS / "dotnet/PlaceContext.Sdk/PlaceContext.Sdk.csproj"
		project = xml.sax.saxutils.escape(str(sdk))
		reference = f'<ProjectReference Include="{project}" />'
		package_source = work / "packages"
		if packaged:
			build(dotnet, "pack", str(sdk), "-o", str(package_source), "-m:1", "-nr:false")
			version = next(package_source.glob("PlaceContext.Sdk.*.nupkg")).name.removeprefix("PlaceContext.Sdk.").removesuffix(".nupkg")
			reference = f'<PackageReference Include="PlaceContext.Sdk" Version="{version}" />'
			env["NUGET_PACKAGES"] = str(work / "cache")
		put(work, "Program.cs", source)
		csproj = put(work, "NestedContract.csproj", f"""<Project Sdk="Microsoft.NET.Sdk">
	<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
	<ItemGroup>{reference}</ItemGroup>
</Project>
""")
		build(dotnet, "build", csproj, "-m:1", "-nr:false", "/p:UseSharedCompilation=false",
			  *([f"-p:RestoreSources={package_source}"] if packaged else []))
		return [dotnet, str(work / "bin/Debug/net10.0/NestedContract.dll")], env
	if language == "java":
		gson = str(Path(env["GSON_JAR"]).resolve())
		java_sources = sorted((SDKS / "java/src/main/java").rglob("*.java"))
		source_file = put(work, "NestedContract.java", source)
		classpath = os.pathsep.join([str(work), gson])
		if packaged:
			classes = work / "sdk-classes"
			classes.mkdir()
			build("javac", "--release", "17", "-cp", gson, "-d", str(classes), *map(str, java_sources))
			jar = work / "placecontext-sdk.jar"
			build("jar", "cf", str(jar), "-C", str(classes), ".")
			classpath += os.pathsep + str(jar)
			java_sources = []
		build("javac", "--release", "17", "-cp", classpath, "-d", str(work), source_file, *map(str, java_sources))
		return ["java", "-cp", classpath, "NestedContract"], env
	if language == "rust":
		sdk = SDKS / "rust"
		if packaged:
			env["CARGO_TARGET_DIR"] = str(work / "pack")
			build("cargo", "package", "--locked", "--no-verify", "--allow-dirty", "--manifest-path", str(sdk / "Cargo.toml"))
			archive = next((work / "pack/package").glob("placecontext-sdk-*.crate"))
			build("tar", "xf", str(archive))
			sdk = work / archive.stem
		put(work, "src/main.rs", source)
		cargo = put(work, "Cargo.toml", f"""[package]
name = "nested-contract"
version = "0.0.0"
edition = "2024"
[dependencies]
placecontext-sdk = {{ path = {json.dumps(str(sdk))} }}
serde_json = "1"
tokio = {{ version = "1", features = ["rt", "macros"] }}
""")
		lock = (SDKS / "rust/Cargo.lock").read_text(encoding="utf-8")
		put(work, "Cargo.lock", lock + '\n[[package]]\nname = "nested-contract"\nversion = "0.0.0"\ndependencies = ["placecontext-sdk", "serde_json", "tokio"]\n')
		target = Path(env.get("PLACECONTEXT_TEST_CARGO_TARGET", str(work / "target")))
		build("cargo", "build", "--locked", "--manifest-path", cargo, "--target-dir", str(target))
		return [str(target / "debug/nested-contract")], env
	if language == "node":
		import_name = (SDKS / "node/index.mjs").as_uri()
		if packaged:
			build("npm", "pack", str(SDKS / "node"), "--ignore-scripts", "--pack-destination", str(work))
			build("npm", "install", "--ignore-scripts", "--no-audit", "--no-fund", str(next(work.glob("*.tgz"))))
			import_name = "@placecontext/sdk"
		return ["node", put(work, "nested.mjs", f"import {{App}} from {json.dumps(import_name)};\n" + source)], env
	if language == "python":
		sdk = SDKS / "python"
		if packaged:
			python = env.get("PYTHON", "python3")
			build(python, "-m", "pip", "wheel", "--no-deps", "--no-build-isolation", str(sdk))
			sdk = work / "installed"
			build(python, "-m", "pip", "install", "--no-deps", "--target", str(sdk), str(next(work.glob("*.whl"))))
		env["PYTHONPATH"] = str(sdk)
		return [env.get("PYTHON", "python3"), put(work, "nested.py", source)], env
	sdk = SDKS / "ruby"
	executable = env.get("RUBY", "ruby")
	if packaged:
		gem = env.get("GEM", "gem")
		archive = work / "candidate.gem"
		run([gem, "build", "placecontext.gemspec", "--output", str(archive)], env=env, cwd=sdk)
		build(gem, "install", "--local", "--no-document", "--install-dir", str(work / "installed"), str(archive))
		env["GEM_HOME"] = str(work / "installed")
	else:
		env["RUBYLIB"] = os.pathsep.join(filter(None, (str(sdk / "lib"), env.get("RUBYLIB"))))
	return [executable, put(work, "nested.rb", source)], env


def verify_manifest(command, env, language):
	manifest = json.loads(run([*command, "manifest"], env=env))
	assert manifest["version"] == 8, manifest
	workflows = {flow["key"]: flow for flow in manifest["workflows"]}
	assert list(workflows) == ["orders", "review-details"], manifest
	parent, child = (workflows[key]["steps"] for key in workflows)
	assert {key: value for key, value in parent[0].items() if value is not None} == {
		"type": "subWorkflow", "key": "nested", "childWorkflow": "review-details", "nextStep": "approve",
	}, parent
	assert parent[1]["type"] == "humanInput" and parent[1]["responseField"] == "approved", parent
	assert child[0]["type"] == "job" and child[0]["job"] == "compute", child
	print(f"{language}: nested v8 manifest verified", flush=True)


class NoRedirect(urllib.request.HTTPRedirectHandler):
	def redirect_request(self, *args, **kwargs):
		return None


def server_json(endpoint, path, token, body, *, mcp=False):
	data = json.dumps(body).encode("utf-8")
	request = urllib.request.Request(
		endpoint + path, data=data, headers={
			"X-Api-Key": token, "Content-Type": "application/json",
			"Accept": "application/json, text/event-stream" if mcp else "application/json",
			**({"MCP-Protocol-Version": "2025-06-18"} if mcp else {}),
		},
	)
	opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
	try:
		with opener.open(request, timeout=15) as response:
			raw = response.read().decode("utf-8")
			if response.headers.get_content_type() == "text/event-stream":
				raw = next(line.removeprefix("data: ") for line in raw.splitlines() if line.startswith("data: "))
			return json.loads(raw)
	except urllib.error.HTTPError as exc:
		raise RuntimeError(f"{path} returned HTTP {exc.code}: {exc.read().decode()}") from None


def mcp_tool(endpoint, token, name, arguments):
	response = server_json(endpoint, "/mcp", token, {
		"jsonrpc": "2.0", "id": 1, "method": "tools/call",
		"params": {"name": name, "arguments": arguments},
	}, mcp=True)
	assert "error" not in response, response
	result = response["result"]
	assert not result.get("isError"), result
	return json.loads(result["content"][0]["text"])


def state_until(loader, expected, worker):
	deadline = time.monotonic() + 120
	while time.monotonic() < deadline:
		if worker.poll() is not None:
			raise RuntimeError(f"The SDK worker exited with status {worker.returncode}")
		state = loader()
		if state.get("status") == expected:
			return state
		assert not state.get("terminal"), state
		time.sleep(.5)
	raise AssertionError(f"Expected {expected}, got {state}")


def child_runs(env, child_id, project):
	# Optional, read-only trace verification against the disposable acceptance database.
	psql = env.get("PLACECONTEXT_TEST_PSQL")
	if not psql:
		return None
	query = f"""SELECT "Id", "Status" FROM chain_runs
WHERE "ChainId" = '{uuid.UUID(child_id)}' AND "ProjectId" = '{uuid.UUID(project)}';"""
	return set(run([psql, "-XAt", "-v", "ON_ERROR_STOP=1", "-c", query], env=env).splitlines())


def verify_live(command, env, language, endpoint, project, work):
	api_key = env["PLACECONTEXT_API_KEY"]
	pat = env["PLACECONTEXT_TEST_MCP_TOKEN"]
	base = f"/api/v1/projects/{project}/code"
	sync = [*command, "sync", endpoint, project]
	first, repeat = (json.loads(run(sync, env=env)) for _ in range(2))
	synced = {item["key"]: item["id"] for item in first["items"] if item["kind"] == "workflow"}
	assert set(synced) == {"orders", "review-details"}, first
	assert synced == {item["key"]: item["id"] for item in repeat["items"] if item["kind"] == "workflow"}, repeat
	assert all(item["status"] == "unchanged" for item in repeat["items"]), repeat

	previous = child_runs(env, synced["review-details"], project)
	with (work / "worker.log").open("w+") as log:
		worker = subprocess.Popen([*command, "worker", endpoint, project], env=env, stdout=log, stderr=log)
		try:
			invocation = server_json(endpoint, base + "/invoke", api_key, {
				"package": f"nested-{language}", "path": "workflows/orders", "input": {"requestedUnits": 7},
			})
			assert invocation["definitionId"] == synced["orders"], invocation

			def receipt():
				return mcp_tool(endpoint, pat, "get_job_chain_submission", {"trackingId": invocation["trackingId"]})

			waiting = state_until(receipt, "AwaitingInput", worker)
			assert waiting["chainRunId"] == invocation["runId"], waiting
			assert waiting["steps"][0]["status"] == "Succeeded", waiting
			resume = waiting["inputRequest"]
			assert resume["responseType"] == "yesNo", resume
			index = resume["steps"][0]["index"]
			if previous is not None:
				traces = child_runs(env, synced["review-details"], project) - previous
				assert len(traces) == 1 and next(iter(traces)).endswith("|Succeeded"), traces
			mcp_tool(endpoint, pat, "resume_job_chain", {
				"chainRunId": invocation["runId"], "inputRequestId": resume["id"],
				"valuesJson": json.dumps({str(index): {"approved": True}}),
			})
			final = state_until(receipt, "Succeeded", worker)
			assert final["chainRunId"] == invocation["runId"], final
			assert [s["status"] for s in final["steps"]] == ["Succeeded"] * 3, final
			if previous is not None:
				assert child_runs(env, synced["review-details"], project) - previous == traces
		except Exception as exc:
			log.seek(0)
			raise RuntimeError(f"{language} live verification failed: {exc}; worker: {log.read()}") from exc
		finally:
			if worker.poll() is None:
				worker.terminate()
				try:
					worker.wait(timeout=5)
				except subprocess.TimeoutExpired:
					worker.kill()
					worker.wait(timeout=5)
	print(f"{language}: live parent/child + approval verified on run {invocation['runId']}", flush=True)


def main():
	parser = argparse.ArgumentParser(description=__doc__)
	parser.add_argument("--packaged", action="store_true", help="Compile/install consumers from package artifacts.")
	parser.add_argument("--language", choices=SOURCES, help="Run just one consumer.")
	parser.add_argument("--endpoint", help="Run against a local disposable PlaceContext server.")
	parser.add_argument("--project", help="Project UUID on the disposable server.")
	args = parser.parse_args()
	if args.endpoint:
		url = urllib.parse.urlparse(args.endpoint)
		if url.scheme != "http" or url.hostname not in ("127.0.0.1", "::1", "localhost") or url.username or url.query or url.fragment or url.path not in ("", "/"):
			parser.error("--endpoint must be a loopback HTTP origin")
		if not args.project:
			parser.error("--project is required with --endpoint")
		try:
			uuid.UUID(args.project)
		except ValueError:
			parser.error("--project must be a UUID")
	for language in ([args.language] if args.language else SOURCES):
		with TemporaryDirectory(prefix=f"pc-nested-{language}-") as directory:
			command, env = consumer(language, Path(directory), args.packaged)
			verify_manifest(command, env, language)
			if args.endpoint:
				verify_live(command, env, language, args.endpoint.rstrip("/"), args.project, Path(directory))


if __name__ == "__main__":
	main()

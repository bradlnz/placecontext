"""Exercise the same queue declarations through each SDK and compare their manifest."""
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import xml.sax.saxutils

ROOT = Path(__file__).resolve().parents[2]
SDKS = ROOT / "sdks"
DEFAULT = dict(
    key="intake", workflow="orders", name="intake", enabled=False,
    messageTtlSeconds=86400, receiptRetentionDays=30, maxAttempts=3,
    retryDelaySeconds=3, deliveryDelaySeconds=0,
)
CUSTOM = dict(
    key="urgent", workflow="orders", name="Urgent orders", enabled=True,
    messageTtlSeconds=900, receiptRetentionDays=14, maxAttempts=5,
    retryDelaySeconds=10, deliveryDelaySeconds=120,
)
SOURCES = {
    "dotnet": '''
using System;
using PlaceContext.Sdk;
Console.WriteLine(new PlaceContextApp("queue-contract").Register<Orders>().Manifest().ToJsonString());

[Workflow("orders")]
[Queue("intake")]
[Queue("urgent", Name = "Urgent orders", Enabled = true, MessageTtlSeconds = 900,
       ReceiptRetentionDays = 14, MaxAttempts = 5, RetryDelaySeconds = 10, DeliveryDelaySeconds = 120)]
class Orders {
    [Job("prepare"), Step("prepare")] public static int Prepare() => 1;
}
''',
    "java": '''
import io.placecontext.sdk.*;
class QueueContract {
    @Workflow("orders")
    @WorkflowQueue(value="intake", workflow="orders")
    @WorkflowQueue(value="urgent", workflow="orders", name="Urgent orders", enabled=true,
                   messageTtlSeconds=900, receiptRetentionDays=14, maxAttempts=5,
                   retryDelaySeconds=10, deliveryDelaySeconds=120)
    public static class Orders {
        @Job("prepare") @Step(key="prepare") public static int prepare() { return 1; }
    }
    public static void main(String[] args) throws Exception {
        System.out.println(new PlaceContextApp("queue-contract").register(Orders.class).manifest());
    }
}
''',
    "node": '''
const app = new App("queue-contract");
class Orders { static prepare = app.job("prepare", () => 1, {stepKey:"prepare"}); }
app.workflow("orders", Orders);
app.queue("intake", {workflow:"orders"});
app.queue("urgent", {workflow:"orders", name:"Urgent orders", enabled:true,
  messageTtlSeconds:900, receiptRetentionDays:14, maxAttempts:5, retryDelaySeconds:10, deliveryDelaySeconds:120});
console.log(JSON.stringify(app.manifest()));
''',
    "python": '''
import json
from placecontext import App
app = App("queue-contract")
@app.workflow("orders")
class Orders:
    @staticmethod
    @app.step("prepare")
    @app.job("prepare")
    def prepare(): return 1
app.queue("intake", workflow="orders")
app.queue("urgent", workflow="orders", name="Urgent orders", enabled=True,
          message_ttl_seconds=900, receipt_retention_days=14, max_attempts=5,
          retry_delay_seconds=10, delivery_delay_seconds=120)
print(json.dumps(app.manifest()))
''',
    "ruby": '''
require "json"
require "placecontext"
APP = PlaceContext::App.new("queue-contract")
class Orders
    Prepare = APP.job("prepare", step_key: "prepare") { 1 }
end
APP.workflow("orders", Orders)
APP.queue("intake", workflow: "orders")
APP.queue("urgent", workflow: "orders", name: "Urgent orders", enabled: true,
          message_ttl_seconds: 900, receipt_retention_days: 14, max_attempts: 5,
          retry_delay_seconds: 10, delivery_delay_seconds: 120)
puts JSON.generate(APP.manifest)
''',
    "rust": '''
use placecontext_sdk::{App, Queue, ResponseType, Step, Workflow};
fn main() -> Result<(), placecontext_sdk::Error> {
    let mut app = App::new("queue-contract")?;
    app.register_workflow(Workflow::new("orders", vec![
        Step::human("approve", "Approve?", "approved", ResponseType::YesNo),
    ]))?;
    app.register_queue(Queue::new("intake", "orders"))?;
    let mut q = Queue::new("urgent", "orders");
    q.name = "Urgent orders".into();
    q.enabled = true;
    q.message_ttl_seconds = 900;
    q.receipt_retention_days = 14;
    q.max_attempts = 5;
    q.retry_delay_seconds = 10;
    q.delivery_delay_seconds = 120;
    app.register_queue(q)?;
    println!("{}", app.manifest()?);
    Ok(())
}
''',
}


def put(work, name, content):
    path = work / name
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")
    return str(path)


def manifest(language, work):
    source = SOURCES[language]
    env = dict(os.environ, PYTHONPATH=str(SDKS / "python"))
    env["RUBYLIB"] = os.pathsep.join(filter(None, (str(SDKS / "ruby/lib"), env.get("RUBYLIB"))))

    def run(args):
        return subprocess.run(args, env=env, check=True, capture_output=True, text=True, timeout=180).stdout

    if language == "dotnet":
        executable = env.get("DOTNET", "dotnet")
        project = xml.sax.saxutils.escape(str(SDKS / "dotnet/PlaceContext.Sdk/PlaceContext.Sdk.csproj"))
        put(work, "Program.cs", source)
        path = put(work, "QueueContract.csproj", f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><ProjectReference Include="{project}" /></ItemGroup>
</Project>
""")
        run([executable, "build", path, "-m:1", "-nr:false", "/p:UseSharedCompilation=false"])
        return run([executable, str(work / "bin/Debug/net10.0/QueueContract.dll")])
    if language == "java":
        gson = env["GSON_JAR"]
        java_sources = sorted((SDKS / "java/src/main/java").rglob("*.java"))
        run(["javac", "-cp", gson, "-d", str(work), put(work, "QueueContract.java", source), *map(str, java_sources)])
        return run(["java", "-cp", os.pathsep.join([str(work), gson]), "QueueContract"])
    if language == "rust":
        put(work, "src/main.rs", source)
        cargo = put(work, "Cargo.toml", f"""[package]
name = "queue-contract"
version = "0.0.0"
edition = "2024"
[dependencies]
placecontext-sdk = {{ path = {json.dumps(str(SDKS / "rust"))} }}
""")
        lock = (SDKS / "rust/Cargo.lock").read_text(encoding="utf-8")
        put(work, "Cargo.lock", lock + '\n[[package]]\nname = "queue-contract"\nversion = "0.0.0"\ndependencies = ["placecontext-sdk"]\n')
        return run(["cargo", "run", "--quiet", "--locked", "--manifest-path", cargo])
    if language == "node":
        path = (SDKS / "node/index.mjs").as_uri()
        source = f"import {{ App }} from {json.dumps(path)};\n" + source
    binary, extension = {"node": ("node", "mjs"), "python": ("python3", "py"),
                         "ruby": (env.get("RUBY", "ruby"), "rb")}[language]
    return run([binary, put(work, "contract." + extension, source)])


def main():
    for language in SOURCES:
        with TemporaryDirectory(prefix=f"placecontext-{language}-queues-") as directory:
            try:
                actual = json.loads(manifest(language, Path(directory)))
                assert actual["version"] == 5, actual
                assert [item["key"] for item in actual["workflows"]] == ["orders"], actual
                assert sorted(actual["queues"], key=lambda item: item["key"]) == [DEFAULT, CUSTOM], actual
            except subprocess.CalledProcessError as error:
                raise RuntimeError(f"{language} queue contract failed: {error.stderr or error.stdout}") from error
            print(f"{language}: queue v5 contract verified", flush=True)


if __name__ == "__main__":
    main()

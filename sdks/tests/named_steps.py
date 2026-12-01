"""Compile and exercise named routing and legacy manifests in all five SDKs.

Set DOTNET or GSON_JAR if they are outside their usual install locations.
"""
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import unittest

ROOT = Path(__file__).resolve().parents[2]
GSON = Path(os.environ.get(
    "GSON_JAR", Path.home() / ".m2/repository/com/google/code/gson/gson/2.15.0/gson-2.15.0.jar"
))
DOTNET = os.environ.get("DOTNET", "dotnet")

# Place the entry last and a target before its predecessors to exercise graph sorting.
CASES = {
    "branch": [
        ("finish", None, None, None),
        ("yes", "finish", None, None),
        ("gate", "yes", "eq:approved:true", "no"),
        ("no", "finish", None, None),
        ("start", "gate", None, None),
    ],
    "short_circuit": [
        ("target", "$end", None, None),
        ("start", "target", "eq:approved:true", None),
    ],
    "delay": [("finish", None, None, None, 300), ("start", "finish", "eq:approved:true", None)],
    "timeout": [
        ("finish", None, None, None), ("expired", None, None, None),
        ("start", "finish", None, None, 15, 90, "expired", "human"),
    ],
    "external_timeout": [("start", None, None, None, None, 90, None, "external")],
    "jev_timeout": [("start", None, None, None, None, 90, None, "jev")],
    "job_timeout": [("start", None, None, None, None, 90)],
    "timeout_without_ttl": [
        ("start", None, None, None, None, None, "expired", "human"), ("expired", None, None, None),
    ],
    "missing_timeout_target": [("start", None, None, None, None, 90, "missing", "human")],
    "invalid_delay": [("start", None, None, None, -1)],
    "legacy_delay": [(1, None, None, None, 300)],
    "conditional_delay": [("start", None, "eq:approved:true", None, 300)],
    "legacy": [(2, None, None, None), (1, None, None, None)],
    "unknown": [("start", "missing", None, None)],
    "cycle": [("start", "a", None, None), ("a", "b", None, None), ("b", "a", None, None)],
    "duplicate": [("start", "same", None, None), ("same", None, None, None), ("same", None, None, None)],
    "invalid_key": [("$end", None, None, None)],
    "unreachable": [("start", None, None, None), ("orphan", None, None, None)],
    "mixed": [("start", None, None, None), (1, None, None, None)],
    "else_without_when": [("start", "$end", None, "$end")],
    "identical_targets": [("start", "finish", "eq:approved:true", "finish"), ("finish", None, None, None)],
}


def args(lang, key, nxt, condition, otherwise, delay=None, response_timeout=None, on_timeout=None):
    fields = {
        "dotnet": ("NextStep", "When", "ElseStep", " = "),
        "java": ("nextStep", "when", "elseStep", "="),
        "node": ("nextStep", "when", "elseStep", ": "),
        "python": ("next_step", "when", "else_step", "="),
        "ruby": ("next_step", "when_condition", "else_step", ": "),
    }
    a, b, c, sep = fields[lang]
    routing = [f"{name}{sep}{json.dumps(value)}" for name, value in ((a, nxt), (b, condition), (c, otherwise)) if value is not None]
    if delay is not None:
        name = {"dotnet": "DelaySeconds", "java": "delaySeconds", "node": "delaySeconds",
                "python": "delay_seconds", "ruby": "delay_seconds"}[lang]
        routing.append(f"{name}{sep}{delay}")
    camel = lang in {"java", "node"}
    if response_timeout is not None:
        name = "ResponseTimeoutSeconds" if lang == "dotnet" else "responseTimeoutSeconds" if camel else "response_timeout_seconds"
        routing.append(f"{name}{sep}{response_timeout}")
    if on_timeout is not None:
        name = "OnTimeoutStep" if lang == "dotnet" else "onTimeoutStep" if camel else "on_timeout_step"
        routing.append(f"{name}{sep}{json.dumps(on_timeout)}")
    if lang in {"java", "node", "ruby"}:
        name = "key" if lang == "java" else ("stepKey" if lang == "node" else "step_key")
        if isinstance(key, int):
            name = "value" if lang == "java" else "order"
        routing.insert(0, f"{name}{sep}{json.dumps(key)}")
    else:
        routing.insert(0, json.dumps(key))
    return ", ".join(routing)


def render(lang, cases):
    src = {
        "dotnet": "using System;\nusing PlaceContext.Sdk;\n",
        "java": "import io.placecontext.sdk.*;\n",
        "node": f"import {{ App }} from {json.dumps((ROOT / 'sdks/node/index.mjs').as_uri())};\n",
        "python": "from placecontext import App\n",
        "ruby": "require 'placecontext'\n",
    }[lang]
    for index, (_, steps) in enumerate(cases.items()):
        t = f"Flow{index}"
        src += {
            "dotnet": f'[Workflow("flow")]\npublic class {t} {{\n',
            "java": f'  @Workflow("flow") public static class {t} {{\n',
            "node": f"const app{index} = new App('test');\nclass {t} {{\n",
            "python": f"app{index} = App('test')\n@app{index}.workflow('flow')\nclass {t}:\n",
            "ruby": f"APP{index} = PlaceContext::App.new('test')\nclass {t}\n",
        }[lang]
        for i, step in enumerate(steps):
            opts = args(lang, *step[:7])
            kind = step[7] if len(step) > 7 else "job"
            if kind == "human":
                src += {
                    "dotnet": f'    [HumanInTheLoop("job{i}", "Review", "answer"), Step({opts})] public static void Review{i}() {{ }}\n',
                    "java": f'    @HumanInTheLoop(value="job{i}", instructions="Review", responseField="answer") @Step({opts}) public static void review{i}() {{ }}\n',
                    "node": f"  static job{i} = app{index}.human('job{i}', {{ instructions: 'Review', responseField: 'answer', {opts} }});\n",
                    "python": f"    @staticmethod\n    @app{index}.step({opts})\n    @app{index}.human(key='job{i}', instructions='Review', response_field='answer')\n    def job{i}(): pass\n",
                    "ruby": f"  Job{i} = APP{index}.human('job{i}', instructions: 'Review', response_field: 'answer', {opts})\n",
                }[lang]
                continue
            if kind in {"external", "jev"}:
                src += {
                    "dotnet": f'    [AgentInTheLoop("job{i}", "Review", "answer", Provider = "{kind}"), Step({opts})] public static void Review{i}() {{ }}\n',
                    "java": f'    @AgentInTheLoop(value="job{i}", instructions="Review", responseField="answer", provider="{kind}") @Step({opts}) public static void review{i}() {{ }}\n',
                    "node": f"  static job{i} = app{index}.agent('job{i}', {{ instructions: 'Review', responseField: 'answer', agentProvider: '{kind}', {opts} }});\n",
                    "python": f"    @staticmethod\n    @app{index}.step({opts})\n    @app{index}.agent(key='job{i}', instructions='Review', response_field='answer', provider='{kind}')\n    def job{i}(): pass\n",
                    "ruby": f"  Job{i} = APP{index}.agent('job{i}', instructions: 'Review', response_field: 'answer', provider: '{kind}', {opts})\n",
                }[lang]
                continue
            src += {
                "dotnet": f'    [Job("job{i}"), Step({opts})] public static int Job{i}() => 1;\n',
                "java": f'    @Job("job{i}") @Step({opts}) public static int job{i}() {{ return 1; }}\n',
                "node": f"  static job{i} = app{index}.job('job{i}', () => 1, {{ {opts} }});\n",
                "python": f"    @staticmethod\n    @app{index}.step({opts})\n    @app{index}.job('job{i}')\n    def job{i}(): return 1\n",
                "ruby": f"  Job{i} = APP{index}.job('job{i}', {opts}) {{ 1 }}\n",
            }[lang]
        src += {"dotnet": "}\n", "java": "  }\n", "node": f"}}\napp{index}.workflow('flow', {t});\n",
                "python": "\n", "ruby": f"end\nAPP{index}.workflow('flow', {t})\n"}[lang]

    indexes = range(len(cases))
    if lang == "dotnet":
        patterns = "\n".join(f'{i} => new PlaceContextApp("test").Register<Flow{i}>().Manifest(),' for i in indexes)
        return (src.replace("using PlaceContext.Sdk;\n", "using PlaceContext.Sdk;\n"
                "public static class Fixture { public static void Main(string[] args) {\n"
                f"Console.WriteLine((int.Parse(args[0]) switch {{\n{patterns}\n"
                '_ => throw new ArgumentException() }).ToJsonString());\n} }\n'))
    if lang == "java":
        patterns = "\n".join(f'case {i} -> new PlaceContextApp("test").register(Flow{i}.class).manifest();' for i in indexes)
        return (src.replace("import io.placecontext.sdk.*;\n", "import io.placecontext.sdk.*;\n"
                "public class Fixture {\n") + "public static void main(String[] args) throws Exception {\n"
                f"System.out.println(switch (Integer.parseInt(args[0])) {{\n{patterns}\n"
                'default -> throw new IllegalArgumentException(); });\n} }\n')
    if lang == "node":
        return src + f"console.log(JSON.stringify([{', '.join(f'app{i}' for i in indexes)}][process.argv[2]].manifest()));\n"
    if lang == "python":
        return src + "import json, sys\n" + f"print(json.dumps([{', '.join(f'app{i}' for i in indexes)}][int(sys.argv[1])].manifest()))\n"
    return src + "require 'json'\n" + f"puts JSON.generate([{', '.join(f'APP{i}' for i in indexes)}].fetch(Integer(ARGV[0])).manifest)\n"


class NamedStepTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = TemporaryDirectory(prefix="placecontext-named-steps-")
        cls.addClassCleanup(tmp.cleanup)
        work = Path(tmp.name)
        cls.commands = {}
        for lang, name in {"dotnet": "Fixture.cs", "java": "Fixture.java", "python": "fixture.py",
                           "node": "fixture.mjs", "ruby": "fixture.rb"}.items():
            source = work / name
            source.write_text(render(lang, CASES), encoding="utf-8")
            if lang == "dotnet":
                project = work / "Fixture.csproj"
                sdk = ROOT / "sdks/dotnet/PlaceContext.Sdk/PlaceContext.Sdk.csproj"
                project.write_text(
                    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
                    '<TargetFramework>net10.0</TargetFramework></PropertyGroup>'
                    f'<ItemGroup><ProjectReference Include="{sdk}" /></ItemGroup></Project>'
                )
                subprocess.run([DOTNET, "build", str(project), "--nologo"], check=True, cwd=ROOT, timeout=90)
                cls.commands[lang] = [DOTNET, str(work / "bin/Debug/net10.0/Fixture.dll")]
            elif lang == "java":
                sources = sorted((ROOT / "sdks/java/src/main/java").rglob("*.java"))
                subprocess.run(["javac", "-cp", str(GSON), "-d", str(work), str(source), *map(str, sources)],
                               check=True, timeout=30)
                cls.commands[lang] = ["java", "-cp", os.pathsep.join(map(str, (work, GSON))), "Fixture"]
            else:
                cls.commands[lang] = [{"python": "python3", "node": "node", "ruby": "ruby"}[lang], str(source)]
        cls.env = dict(os.environ, PYTHONPATH=str(ROOT / "sdks/python"))
        cls.env["RUBYLIB"] = os.pathsep.join(filter(None, (str(ROOT / "sdks/ruby/lib"), os.environ.get("RUBYLIB"))))

    def run_case(self, language, case):
        return subprocess.run([*self.commands[language], str(list(CASES).index(case))],
                              env=self.env, capture_output=True, text=True, timeout=10)

    def test_valid_graphs_and_numeric_compatibility(self):
        for language in self.commands:
            for case in ("legacy", "branch", "short_circuit", "identical_targets", "delay"):
                with self.subTest(language=language, case=case):
                    run = self.run_case(language, case)
                    self.assertEqual(0, run.returncode, run.stderr)
                    manifest = json.loads(run.stdout)
                    steps = manifest["workflows"][0]["steps"]
                    if case == "legacy":
                        self.assertEqual(1, manifest["version"])
                        self.assertEqual(["job1", "job0"], [step["job"] for step in steps])
                        self.assertTrue(all({"key", "nextStep", "elseStep", "delaySeconds"}.isdisjoint(step) for step in steps))
                    else:
                        self.assertEqual(3 if case == "delay" else 2, manifest["version"])
                        self.assertNotIn("delaySeconds", steps[0])
                        self.assertEqual("start", steps[0]["key"])
                        self.assertEqual("$end", steps[-1]["nextStep"])
                        if case == "delay":
                            self.assertEqual(300, steps[1]["delaySeconds"])
                            self.assertEqual("finish", steps[0]["nextStep"])
                        elif case == "branch":
                            self.assertEqual(["start", "gate", "no", "yes", "finish"], [s["key"] for s in steps])
                            self.assertEqual(("yes", "no", "eq:approved:true"), tuple(steps[1][k] for k in ("nextStep", "elseStep", "when")))
                        else:
                            self.assertEqual("finish" if case == "identical_targets" else "$end", steps[0]["elseStep"])

    def test_response_timeouts_emit_v4_and_follow_the_timeout_only_graph_edge(self):
        for language in self.commands:
            for case in ("timeout", "external_timeout"):
                with self.subTest(language=language, case=case):
                    run = self.run_case(language, case)
                    self.assertEqual(0, run.returncode, run.stderr)
                    manifest = json.loads(run.stdout)
                    steps = manifest["workflows"][0]["steps"]
                    self.assertEqual(4, manifest["version"])
                    self.assertEqual(90, steps[0]["responseTimeoutSeconds"])
                    if case == "timeout":
                        self.assertEqual(["start", "expired", "finish"], [s["key"] for s in steps])
                        self.assertEqual("expired", steps[0]["onTimeoutStep"])
                        self.assertEqual(15, steps[0]["delaySeconds"])
                    else:
                        self.assertNotIn("onTimeoutStep", steps[0])
                        self.assertEqual("external", steps[0]["agentProvider"])

    def test_invalid_graphs_are_rejected_before_sync(self):
        errors = dict(unknown="Unknown next step", cycle="cannot contain cycles", duplicate="unique key",
                      invalid_key="unique key", unreachable="one starting step", mixed="unique key",
                      else_without_when="requires when", invalid_delay="requires a named step",
                      legacy_delay="requires a named step", conditional_delay="requires a named step",
                      jev_timeout="human or external agent step", job_timeout="human or external agent step",
                      timeout_without_ttl="human or external agent step", missing_timeout_target="Unknown next step")
        for language in self.commands:
            for case, message in errors.items():
                with self.subTest(language=language, case=case):
                    run = self.run_case(language, case)
                    self.assertNotEqual(0, run.returncode, run.stdout)
                    self.assertIn(message.lower(), run.stderr.lower())


if __name__ == "__main__":
    unittest.main()

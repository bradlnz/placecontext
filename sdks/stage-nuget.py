"""Build and verify a NuGet release candidate locally. Never uploads anything."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
SDK = ROOT / "sdks/dotnet/PlaceContext.Sdk/PlaceContext.Sdk.csproj"
EXAMPLE = ROOT / "sdks/examples/dotnet"
DOTNET = os.environ.get("DOTNET", "dotnet")
RELEASE_TAG = re.compile(r"sdk-dotnet-v((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))")
NUSPEC = {"n": "http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd"}


def run(*args, cwd=ROOT, env=None, input=None, capture=False):
    return subprocess.run(args, cwd=cwd, env=env, input=input, text=True,
                          capture_output=capture, check=True).stdout


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def validate_release_tag(tag, version):
	match = RELEASE_TAG.fullmatch(tag)
	require(match is not None, "Expected an SDK release tag of the form sdk-dotnet-vMAJOR.MINOR.PATCH")
	tagged_version = match.group(1)
	require(tagged_version == version, f"Release tag version {tagged_version} does not match PackageVersion {version}")
	require(tuple(map(int, tagged_version.split("."))) > (0, 2, 0),
			"The release pipeline is for versions after the manually published SDK 0.2.0")
	return tagged_version


def verify_package(package, package_id, version, commit):
    with ZipFile(package) as archive:
        package_files = archive.namelist()
        spec = ET.fromstring(archive.read(f"{package_id}.nuspec"))
        metadata = spec.find("n:metadata", NUSPEC)
        require(metadata is not None, "Package has no NuGet metadata")
        require(metadata.findtext("n:id", namespaces=NUSPEC) == package_id, "Unexpected package ID")
        require(metadata.findtext("n:version", namespaces=NUSPEC) == version, "Unexpected package version")
        origin = metadata.find("n:repository", NUSPEC)
        require(origin is not None and origin.attrib.get("commit") == commit
                and origin.attrib.get("url") == "https://github.com/bradlnz/placecontext",
                "Package provenance does not match this checkout")
        require({"LICENSE", "README.md", f"lib/net10.0/{package_id}.dll"}.issubset(package_files),
                "Package must carry its licence, README, and .NET 10 assembly")
        for name in ("LICENSE", "README.md"):
            require(archive.read(name) == (SDK.parent / name).read_bytes(),
                    f"Packaged {name} does not match source")


def verify_consumer(package, package_id, version, work):
    consumer = work / "consumer"
    consumer.mkdir()
    for file in EXAMPLE.glob("*.cs"):
        shutil.copyfile(file, consumer / file.name)
    project = consumer / "Orders.csproj"
    project.write_text(f'''<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup><PackageReference Include="{package_id}" Version="[{version}]" /></ItemGroup>
</Project>
''', encoding="utf-8")
    # Do not consult the developer's NuGet sources, global packages, or fallback folders.
    config = work / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear /></packageSources>"
                      "<fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>",
                      encoding="utf-8")
    env = dict(os.environ, NUGET_PACKAGES=str(work / "packages"))
    run(DOTNET, "restore", str(project), "--source", str(package.parent), "--configfile", str(config),
        "--no-http-cache", "-p:NuGetAudit=false", cwd=consumer, env=env)
    assets = json.loads((consumer / "obj/project.assets.json").read_text(encoding="utf-8"))
    library = assets["libraries"].get(f"{package_id}/{version}")
    require(library is not None and library["type"] == "package",
            "Consumer must restore the SDK as a package, not a project reference")
    require((work / "packages" / package_id.lower() / version / "lib/net10.0" / f"{package_id}.dll").is_file(),
            "SDK assembly was not restored into the isolated package cache")
    run(DOTNET, "build", str(project), "-c", "Release", "--no-restore", cwd=consumer, env=env)
    assembly = consumer / "bin/Release/net10.0/Orders.dll"
    manifest = json.loads(run(DOTNET, str(assembly), "manifest", cwd=consumer, env=env, capture=True))
    require(manifest.get("version") == 2, "Expected a routed SDK manifest")
    order = next(w for w in manifest["workflows"] if w["key"] == "order")
    steps = {s["key"]: s for s in order["steps"]}
    require(order["steps"][0]["key"] == "prepare"
            and steps["prepare"]["nextStep"] == "review"
            and steps["review"]["nextStep"] == "approval"
            and steps["approval"]["nextStep"] == "complete"
            and steps["complete"]["when"] == "eq:approved:true"
            and steps["complete"]["nextStep"] == "$end"
            and steps["complete"]["elseStep"] == "decline"
            and steps["decline"]["nextStep"] == "$end", "Named routes were not emitted correctly")
    result = json.loads(run(DOTNET, str(assembly), "invoke", "prepare", cwd=consumer, env=env, capture=True,
                            input='{"customer":"Grace","quantity":3}\n'))
    require(result == {"customer": "Grace", "quantity": 3}, "Unexpected SDK invocation result")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="a new or empty directory for the verified package and checksum")
    parser.add_argument("--release-tag", help="verify a public SDK release tag matches the SDK project version")
    args = parser.parse_args()
    out = args.output.resolve()
    require(not out.exists() or (out.is_dir() and not any(out.iterdir())), "Choose a new or empty output directory")
    require(not run("git", "status", "--porcelain", capture=True), "Stage from a clean Git checkout")
    commit = run("git", "rev-parse", "HEAD", capture=True).strip()
    project = ET.parse(SDK)
    package_id = project.findtext("./PropertyGroup/PackageId")
    version = project.findtext("./PropertyGroup/Version")
    require(package_id == "PlaceContext.Sdk" and version, "SDK project must declare package ID and version")
    if args.release_tag is not None:
        validate_release_tag(args.release_tag, version)
    with TemporaryDirectory(prefix="placecontext-nuget-stage-") as temp:
        work = Path(temp)
        feed = work / "feed"
        run(DOTNET, "pack", str(SDK), "-c", "Release", "-o", str(feed), "-p:ContinuousIntegrationBuild=true")
        package = feed / f"{package_id}.{version}.nupkg"
        require(list(feed.glob("*.nupkg")) == [package], "Unexpected output from dotnet pack")
        verify_package(package, package_id, version, commit)
        verify_consumer(package, package_id, version, work)
        out.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(package, out / package.name)
        (out / "SHA256SUMS").write_text(
            f"{hashlib.sha256(package.read_bytes()).hexdigest()}  {package.name}\n", encoding="ascii")
    print(f"Verified {package.name} from {commit}. Staged in {out}. Nothing was published.")


if __name__ == "__main__":
    main()

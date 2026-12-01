"""Build local package-manager artifacts for all SDKs; never publishes packages."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess

ROOT = Path(__file__).resolve().parent
OUT = ROOT / 'dist'
OUT.mkdir(exist_ok=True)

def run(*args, cwd=ROOT):
    subprocess.run(args, cwd=cwd, check=True)

run(os.environ.get('DOTNET', 'dotnet'), 'pack', str(ROOT / 'dotnet/PlaceContext.Sdk'), '-c', 'Release', '-o', str(OUT / 'nuget'))
run('uv', 'build', str(ROOT / 'python'), '--out-dir', str(OUT / 'pypi'))
(OUT / 'npm').mkdir(exist_ok=True)
run('npm', 'pack', '--pack-destination', str(OUT / 'npm'), cwd=ROOT / 'node')
(OUT / 'rubygems').mkdir(exist_ok=True)
ruby = ROOT / 'ruby'
gem = subprocess.check_output(
	('ruby', '-e', 'puts Gem::Specification.load("placecontext.gemspec").file_name'),
	cwd=ruby, text=True).strip()
run('gem', 'build', 'placecontext.gemspec', '--output', str(OUT / 'rubygems' / gem), cwd=ruby)
run(os.environ.get('MVN', 'mvn'), '--batch-mode', 'verify', cwd=ROOT / 'java')
java = OUT / 'maven/io/placecontext/placecontext-sdk/0.2.0'
java.mkdir(parents=True, exist_ok=True)
for artifact in (ROOT / 'java/target').glob('placecontext-sdk-0.2.0*.jar'):
    shutil.copy2(artifact, java)
shutil.copy2(ROOT / 'java/pom.xml', java / 'placecontext-sdk-0.2.0.pom')
files = sorted(p for p in OUT.rglob('*') if p.is_file() and p.name != 'SHA256SUMS' and not p.name.startswith('.'))
assert any(p.suffix == '.nupkg' for p in files) and any(p.suffix == '.whl' for p in files)
assert any(p.suffix == '.tgz' for p in files) and any(p.suffix == '.gem' for p in files)
assert len(list(java.glob('*.jar'))) == 3, 'Java needs binary, sources and Javadoc jars'
(OUT / 'SHA256SUMS').write_text(''.join(f'{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.relative_to(OUT)}\n' for p in files))
print(f'Built {len(files)} package artifacts in {OUT}. Nothing was published.')

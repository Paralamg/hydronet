#!/bin/zsh
set -euo pipefail
root=$PWD
stand=$root/../HydroNet-Research/stage-4.1/step-performance
d=$(mktemp -d /private/tmp/hybrid-wave.XXXXXX)
echo "$d"
cd "$d"
mkdir base tools
cp -R "$stand"/{bench,data} .
cp "$root/docs/research/hybrid-wave/feature_timing.sh" tools/
git -C "$root" archive 24e58a4 src | tar -xf - -C base
python3 - <<'PY'
import csv, shutil
from pathlib import Path
long = Path("data/lineLong")
shutil.copytree("data/line600", long)
arcs = long / "arcs.csv"
rows = list(csv.DictReader(arcs.open()))
main = [a for a in rows if a["Role"] == "main"]
assert len(main) == 40 and all(float(a["LengthM"]) == 15000 for a in main)
lengths = {}
for i, a in enumerate(main):
    length = 540000 if i == 39 else 60000 / 39
    lengths[a["Id"]] = length
    a["LengthM"] = str(length)
profiles = long / "profiles.csv"
points = list(csv.DictReader(profiles.open()))
for p in points:
    if p["ArcId"] in lengths:
        p["XM"] = str(float(p["XM"]) / 15000 * lengths[p["ArcId"]])
for path, data in [(arcs, rows), (profiles, points)]:
    with path.open("w") as f:
        writer = csv.DictWriter(f, fieldnames=data[0].keys())
        writer.writeheader()
        writer.writerows(data)
PY
build_variant() {
    timeout 90 dotnet build bench/HydroBench -c Release -m:1 -p:UseSharedCompilation=false \
        --artifacts-path artifacts/$1 -p:HydroSrc=$PWD/$1/src -p:NuGetAudit=false -v q
}
build_variant base
mkdir current forced
git -C "$root" archive "${1:-8b89c53}" src | tar -xf - -C current
cp -R current/src forced/
python3 - <<'PY'
from pathlib import Path
sim = Path("bench/HydroBench/Sim.cs")
options = "new WaveOptions { MaxSegmentLength"
assert sim.read_text().count(options) == 1
sim.write_text(sim.read_text().replace(options,
    'new WaveOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("DEGREE")!), MaxSegmentLength'))
solver = Path("forced/src/HydroNet.Solvers/DynamicSolver.cs")
text = solver.read_text()
assert text.count("WavePreparationPlan.Build(") == 1
end = text.index(");", text.index("WavePreparationPlan.Build("))
solver.write_text(text[:end] + ', minimumCells: 0, splitLongPipes: Environment.GetEnvironmentVariable("MODE")!.StartsWith("hybrid")' + text[end:])
PY
build_variant current
build_variant forced

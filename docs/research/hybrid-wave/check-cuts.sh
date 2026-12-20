#!/bin/zsh
set -euo pipefail
check=$(mktemp -d "$PWD/check.XXXXXX")
cp -R forced/src "$check/"
python3 - "$check/src/HydroNet.Solvers/Network/WavePreparationPlan.cs" <<'PY'
from pathlib import Path
import sys
plan = Path(sys.argv[1])
text = plan.read_text()
marker = 'return new(first, pipes,'
assert text.count(marker) == 1
plan.write_text(text.replace(marker,
    'Console.Error.WriteLine($"jobs={offsets.Count-1}, cuts={ranges.Count(r=>r.Start>0)}");\n            ' + marker))
PY
timeout 90 dotnet build bench/HydroBench -c Release -m:1 -p:UseSharedCompilation=false \
    --artifacts-path "$check/artifacts" -p:HydroSrc="$check/src" -p:NuGetAudit=false -v q
export HB_ROOT=$PWD DOTNET_TieredCompilation=0 DEGREE=4
for net in ring3 line600 lineLong; do
    sc=freq
    if [[ $net == ring3 ]]; then sc=redistribution; fi
    for dx in 500 125; do
        for mode in pipes4 hybrid4; do
            echo "$net $dx $mode" >&2
            MODE=$mode timeout 30 dotnet "$check/artifacts/bin/HydroBench/release/HydroBench.dll" run \
                --net $net --dx $dx --tend 1 --warmup 0 --T 1 --scenario $sc >/dev/null
        done
    done
done

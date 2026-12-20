#!/bin/zsh
set -euo pipefail
export HB_ROOT=$PWD DOTNET_TieredCompilation=0
series=${1:-final}
modes=(base serial pipes2 hybrid2 pipes4 hybrid4 pipes6 hybrid6 auto)
nets=(ring3 line600 lineLong)
reps=3
if [[ $series == pilot ]]; then
    modes=(serial hybrid2 hybrid4 hybrid6 auto)
    reps=1
elif [[ $series == small ]]; then
    nets=(line600 lineLong)
    modes=(base auto)
    reps=7
fi
dir=results/raw/$series
mkdir -p $dir
for net in $nets; do
    sc=freq
    if [[ $net == ring3 ]]; then sc=redistribution; fi
    for dx in 1000 500 250 125; do
        if [[ $series == small && $dx != 1000 ]]; then continue; fi
        for (( rep=1; rep<=reps; rep++ )); do
            for mode in $modes; do
                v=forced
                case $mode in
                    base) v=base; export DEGREE=0;;
                    auto) v=current; export DEGREE=0;;
                    serial) v=current; export DEGREE=1;;
                    *) export DEGREE=${mode[-1]};;
                esac
                export MODE=$mode
                n=$net-$dx-$mode-$rep
                timeout 300 dotnet artifacts/$v/bin/HydroBench/release/HydroBench.dll run \
                    --net $net --dx $dx --tend 120 --warmup 60 --warmup-s 0 --scenario $sc \
                    --T 1 --out $series/$n > $dir/$n.log 2> $dir/$n.err || { cat $dir/$n.err; exit 1; }
                echo "$n $(cat $dir/$n.log)"
            done
            if [[ $series == small ]]; then
                modes=($modes[2] $modes[1])
            else
                modes=($modes[4,-1] $modes[1,3])
            fi
        done
    done
done

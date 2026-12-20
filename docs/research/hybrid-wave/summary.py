"""Вывести таблицу Markdown по полным сериям HydroBench из текущего каталога."""
import json
from pathlib import Path
from statistics import median

modes = "base serial pipes2 hybrid2 pipes4 hybrid4 pipes6 hybrid6 auto".split()
for net in ("ring3", "line600", "lineLong"):
    print(f"\n### {net}\n")
    print("| м | Ячейки МХ | Режим | Медиана, мкс | Мин–макс, мкс | × к базе | × к serial | КиБ/шаг |")
    print("|---:|---:|:---|---:|---:|---:|---:|---:|")
    checksums = []
    for dx in (1000, 500, 250, 125):
        rows = {}
        for mode in modes:
            rows[mode] = [json.loads(Path(f"results/raw/final/{net}-{dx}-{mode}-{r}.json").read_text())
                          for r in range(1, 4)]
        all_rows = sum(rows.values(), [])
        assert all(r["steps"] == 120 and r["T_s"] == 1 and r["events"] > 0
                   and r["options"]["Net"] == net and r["options"]["Dx"] == dx for r in all_rows)
        (checksum, cells), = {(r["checksum"], r["moc_cells"]) for r in all_rows}
        checksums.append(f"{dx} м `{checksum}`")
        times = {m: [r["step_median_us"] for r in runs] for m, runs in rows.items()}
        for mode, t in times.items():
            mem = median(r["alloc_bytes_per_step"] for r in rows[mode]) / 1024
            print(f"| {dx} | {cells} | {mode} | {median(t):.1f} | {min(t):.1f}–{max(t):.1f} | "
                  f"{median(times['base']) / median(t):.2f} | {median(times['serial']) / median(t):.2f} | {mem:.1f} |")
    print("\nКонтрольные суммы для " + ", ".join(checksums) + ".")

if Path("results/raw/small").is_dir():
    print("\n### Дополнительная проверка при 1000 м\n")
    print("| Сеть | Режим | Медиана, мкс | Мин–макс, мкс |")
    print("|:---|:---|---:|---:|")
    for net in ("line600", "lineLong"):
        expected = json.loads(Path(f"results/raw/final/{net}-1000-base-1.json").read_text())["checksum"]
        for mode in ("base", "auto"):
            runs = [json.loads(Path(f"results/raw/small/{net}-1000-{mode}-{r}.json").read_text())
                    for r in range(1, 8)]
            assert all(r["steps"] == 120 and r["checksum"] == expected for r in runs)
            t = [r["step_median_us"] for r in runs]
            print(f"| {net} | {mode} | {median(t):.1f} | {min(t):.1f}–{max(t):.1f} |")

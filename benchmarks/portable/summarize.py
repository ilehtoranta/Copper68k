"""Audit and summarize the paired runs. Requires only Python 3.10+."""
import argparse
import csv
import json
import math
from pathlib import Path
import re
from statistics import median

import dhrystone
from coremark import prepare as coremark


def collect(folder, target, workload, iterations, engines, trials, files):
    manifest = json.loads((folder / target / f"{workload}.json").read_text())
    validate = dhrystone.validate if workload == "dhrystone" else coremark.validate
    if manifest["workload"] != workload or f"-m{target}" not in manifest["options"]:
        raise ValueError(f"{target} {workload}: invalid manifest")
    paired = []
    reference = None
    for name in files:
        group = [dict() for _ in range(trials)]
        with (folder / name).open(newline="") as stream:
            for row in csv.DictReader(stream):
                if row["workload"] != workload:
                    continue
                engine, trial = row["engine"], int(row["trial"])
                if (engine not in engines or not 1 <= trial <= trials or engine in group[trial - 1]
                        or int(row["iterations"]) != iterations or row["image_sha256"] != manifest["sha256"]
                        or int(row["pc"]) != 0x100C or int(row["sp"]) != 0xF0000):
                    raise ValueError(f"{name}: invalid identity or exit {row}")
                words = [int(x, 16) for x in row["words"].split()]
                validate(words, iterations)
                row["seconds"] = float(row["seconds"])
                if len(words) != 32 or not 0 < row["seconds"] < math.inf:
                    raise ValueError(f"{name}: invalid result or duration")
                group[trial - 1][engine] = row
        for trial in group:
            if trial.keys() != set(engines):
                raise ValueError(f"{name}: incomplete trial")
            if reference is None:
                reference = trial["interpreter"]
                if not all(re.fullmatch("[0-9A-F]{64}", reference[k]) for k in ("ram", "state")):
                    raise ValueError(f"{name}: invalid digest")
                if int(reference["instructions"]) <= 0 or int(reference["cycles"]) <= 0:
                    raise ValueError(f"{name}: invalid execution count")
            for engine, row in trial.items():
                fields = ["words"]
                if engine != "unicorn":
                    fields.extend(["instructions", "cycles", "ram", "state"])
                    if not 0 <= int(row["fallback"]) <= int(row["instructions"]):
                        raise ValueError(f"{name}: invalid fallback count")
                for key in fields:
                    if row[key] != reference[key]:
                        raise ValueError(f"{name}: {workload}/{engine} mismatch in {key}")
        paired.extend(group)
    return paired


def summarize(target, name, pairs):
    print(f"{target} {name} ({len(pairs)} trials)")
    for engine in ("interpreter", "baseline", "candidate", "unicorn"):
        if engine not in pairs[0]:
            continue
        rows = [p[engine] for p in pairs]
        times = [r["seconds"] for r in rows]
        ratios = [r["seconds"] / p["candidate"]["seconds"] for r, p in zip(rows, pairs)]
        print(f"  {engine:12} {median(times):.5f} s [{min(times):.5f}, {max(times):.5f}]"
              f"  candidate speedup {median(ratios):.3f}x [{min(ratios):.3f}, {max(ratios):.3f}]")
        if engine in ("baseline", "candidate"):
            rates = [100 * int(r["fallback"]) / int(r["instructions"]) for r in rows]
            allocations = [int(r["allocated"]) for r in rows]
            installs = sum(int(r["installs"]) > 0 for r in rows)
            print(f"    interpreter fallback {median(rates):.3f}% [{min(rates):.3f}, {max(rates):.3f}]"
                  f"  allocated {median(allocations):,.0f} B  translation in {installs} passes")


def controls(folder):
    # In these diagnostic runs baseline/candidate are just worker slots.
    # The first slot always loads the guarded build.
    engines = ["interpreter", "baseline", "candidate"]
    for mode in ("same", "reverse"):
        for i in (1, 2):
            name = f"{mode}-{i}.csv"
            pairs = collect(folder, "68000", "coremark", 16, engines, 12, [Path("controls") / name])
            ratios = [p["candidate"]["seconds"] / p["baseline"]["seconds"] for p in pairs]
            counts = [median(int(p[e]["fallback"]) for p in pairs) for e in engines[1:]]
            print(f"{name} second/first time {median(ratios):.3f}x"
                  f"  fallback medians {counts[0]:,.0f} / {counts[1]:,.0f}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path, nargs="?", default=Path(__file__).with_name("results"))
    folder = parser.parse_args().results
    shared = ["interpreter", "baseline", "candidate", "unicorn"]
    files = [f"portable-{i}.csv" for i in range(1, 4)]
    for name, count in (("dhrystone", 25000), ("coremark", 16)):
        pairs = collect(folder, "68000", name, count, shared, 8, files)
        summarize("68000", name, pairs)
        for i in range(0, len(pairs), 8):
            run = pairs[i:i + 8]
            print(f"    run {1 + i // 8} baseline/candidate "
                  f"{median(p['baseline']['seconds'] / p['candidate']['seconds'] for p in run):.3f}x")
    for name, count, omit in (("dhrystone", 25000, "baseline"), ("coremark", 20, "unicorn")):
        engines = [e for e in shared if e != omit]
        pairs = collect(folder, "68040", name, count, engines, 9, [f"040-{name}.csv"])
        summarize("68040", name, pairs)
    if (folder / "controls").is_dir():
        controls(folder)


if __name__ == "__main__":
    main()

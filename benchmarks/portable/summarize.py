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
        wins = "" if engine == "candidate" else f"  candidate wins {sum(r > 1 for r in ratios)}/{len(pairs)}"
        print(f"  {engine:12} {median(times):.5f} s [{min(times):.5f}, {max(times):.5f}]"
              f"  candidate speedup {median(ratios):.3f}x [{min(ratios):.3f}, {max(ratios):.3f}]{wins}")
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


def summarize_series(folder, target, workload, iterations, engines, trials, files, split=False):
    pairs = collect(folder, target, workload, iterations, engines, trials, files)
    summarize(target, workload, pairs)
    if split:
        # Keep every sample. Split within each process, never by speed or
        # fallback count, to expose work still compiling after warmup.
        for half, label in enumerate(("first half", "second half")):
            window = [pair for i, pair in enumerate(pairs) if (i % trials) * 2 // trials == half]
            summarize(target, f"{workload} {label}", window)
    if len(files) == 1:
        return
    for i in range(0, len(pairs), trials):
        run = pairs[i:i + trials]
        counts = [median(int(p[e]["fallback"]) for p in run) for e in ("baseline", "candidate")]
        print(f"    run {1 + i // trials} baseline/candidate "
              f"{median(p['baseline']['seconds'] / p['candidate']['seconds'] for p in run):.3f}x"
              f"  fallback medians {counts[0]:,} / {counts[1]:,}")


def loop_controls(path):
    images = {
        "register": "f00445d73c378e182f1e7ddc452f9f1e3c0831220c2989729667f69a1737b2ea",
        "ram": "bb55b389f9e4022792a8c422fff5784b78a2649c3fffbdab993289ed16a03629",
    }
    groups = {name: [{} for _ in range(9)] for name in images}
    with path.open(newline="") as stream:
        for row in csv.DictReader(stream):
            name, engine = row["workload"], row["engine"].lower()
            trial, seconds = int(row["trial"]), float(row["seconds"])
            state = tuple(int(row[key]) for key in ("instructions", "pc", "d0", "d1", "ram_80000"))
            expected = (20_000_000, 0) if name == "register" else (0, 20_000_000)
            if (name not in images or row["guest_sha256"] != images[name]
                    or state != (60_000_005, 0x101C, 0, *expected) or not 0 < seconds < math.inf
                    or not 1 <= trial <= 9 or engine in groups[name][trial - 1]):
                raise ValueError(f"{path}: invalid loop sample {row}")
            groups[name][trial - 1][engine] = seconds
    for name, pairs in groups.items():
        if any(pair.keys() != {"baseline", "candidate", "unicorn"} for pair in pairs):
            raise ValueError(f"{path}: incomplete {name} series")
        for engine in ("baseline", "candidate", "unicorn"):
            rates = [60_000_005 / p[engine] / 1_000_000 for p in pairs]
            ratios = [p[engine] / p["candidate"] for p in pairs]
            print(f"{name} {engine} {median(rates):,.1f} MIPS  candidate speedup {median(ratios):.3f}x")


def integer_study(folder, shared, transitions=False):
    prefix = Path("transitions" if transitions else "integer")
    trials = 32 if transitions else 16
    copper = [e for e in shared if e != "unicorn"]
    files = [prefix / f"portable-{i}.csv" for i in range(1, 5)]
    for name, count in (("dhrystone", 25000), ("coremark", 16)):
        summarize_series(folder, "68000", name, count, shared, trials, files, split=True)
    summarize_series(folder, "68040", "dhrystone", 25000, shared, trials,
                     [prefix / "040-dhrystone.csv"], split=True)
    summarize_series(folder, "68040", "coremark", 20, copper, 18,
                     [prefix / f"040-coremark-{i}.csv" for i in range(1, 5)], split=True)
    if transitions:
        loop_controls(folder / prefix / "loops.csv")
        return
    print("Historical regression control (41ec6cb to a1e27a1)")
    summarize_series(folder, "68040", "coremark", 20, copper, 18,
                     [prefix / f"control-{i}.csv" for i in (1, 2)], split=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path, nargs="?", default=Path(__file__).with_name("results"))
    study = parser.add_mutually_exclusive_group()
    study.add_argument("--fallback", action="store_true", help="Audit results/fallback")
    study.add_argument("--integer", action="store_true", help="Audit results/integer and its regression controls")
    study.add_argument("--transitions", action="store_true", help="Audit results/transitions")
    args = parser.parse_args()
    folder = args.results
    prefix = Path("fallback") if args.fallback else Path()
    shared = ["interpreter", "baseline", "candidate", "unicorn"]
    if args.integer or args.transitions:
        integer_study(folder, shared, args.transitions)
        return
    series = 4 if args.fallback else 3
    files = [prefix / f"portable-{i}.csv" for i in range(1, series + 1)]
    for name, count in (("dhrystone", 25000), ("coremark", 16)):
        summarize_series(folder, "68000", name, count, shared, 8, files)
    # The historical baseline failed the 040 Dhrystone result check.
    dhry_engines = shared if args.fallback else [e for e in shared if e != "baseline"]
    summarize_series(folder, "68040", "dhrystone", 25000, dhry_engines, 8 if args.fallback else 9,
                     [prefix / "040-dhrystone.csv"])
    core_files = [prefix / "040-coremark.csv"]
    if args.fallback:
        core_files.extend(prefix / f"040-coremark-{i}.csv" for i in range(2, 5))
    summarize_series(folder, "68040", "coremark", 20, [e for e in shared if e != "unicorn"], 9, core_files)
    if not args.fallback and (folder / "controls").is_dir():
        controls(folder)


if __name__ == "__main__":
    main()

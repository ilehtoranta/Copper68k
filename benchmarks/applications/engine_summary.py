"""Join the published Copper68k baseline and engine passes after checking coverage and outputs."""

import json
import statistics
import sys
from pathlib import Path

from compare import COMPAT, IMAGES, ORIGINAL, PIN, validate
from compare import key as series_key
from run import HERE, digest
from summarize import read, require, summary

BASE = HERE / "results/1.5.36"


def verify_info(info):
    require(
        info["images"] == IMAGES and info["core"] == PIN["core_net11"],
        "Changed guest image or Copper68k build",
    )
    require(
        info["musashi"] == "313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd"
        and info["unicorn"] == "2.1.4"
        and info["qemu"].startswith("QEMU emulator version 11.1.0 "),
        "Unexpected engine version",
    )
    failures = info["exceptions"]
    require(len(failures) == 3, "Missing setup errors")
    for failure, name in zip(failures, IMAGES[COMPAT], strict=True):
        pc, code = (
            ("0x1460", "4c3c240110624dd3")
            if name == "mixer"
            else ("0x503a", "4c3c2c00431bde83")
        )
        require(
            failure
            == {
                "target": ORIGINAL,
                "workload": name,
                "engine": "unicorn",
                "phase": "setup",
                "error": "UC_ERR_EXCEPTION",
                "pc": pc,
                "bytes": code,
            },
            "Unexpected Unicorn failure",
        )


def select_runs(rows, root):
    # At most one repeat for each busy series, selected by CPU load alone.
    repeats = root / "repeats.csv"
    if not repeats.exists():
        return rows, []
    busy = [r for r in rows if float(r["meanCpuPct"]) > 60]
    retry = read(repeats, len(busy))
    require(
        [(series_key(r), r["pass"]) for r in busy]
        == [(series_key(r), r["pass"]) for r in retry],
        "Unexpected repeat coverage",
    )
    picked = set()
    for first, second in zip(busy, retry, strict=True):
        for sample in (first, second):
            validate(sample["workload"], sample)
            require(0 <= float(sample["meanCpuPct"]) <= 100, "Invalid host load")
        if float(second["meanCpuPct"]) < float(first["meanCpuPct"]):
            picked.add(series_key(first))
    selected = [r for r in rows if series_key(r) not in picked] + [
        r for r in retry if series_key(r) in picked
    ]
    return selected, [list(k) for k in sorted(picked)]


def comparison(root):
    baseline = summary(BASE)
    info = json.loads((root / "engines.json").read_text())
    verify_info(info)
    # 20 short series, six complete timedemos. The original Copper68k runs are separate.
    rows = read(root / "engines.csv", 166)
    rows, replaced = select_runs(rows, root)
    original = read(BASE / "cpu.csv", 64)
    all_rows = rows + [
        dict(row, target=ORIGINAL)
        for row in [*original, dict(baseline["fullDemo"], workload="demo3")]
    ]
    result = {
        "host": baseline["host"],
        "release": baseline["release"],
        "selectedRepeats": replaced,
        "protocol": "Times in milliseconds for passes 0 and median of 3-7. DEMO3 is a single fresh process. QEMU includes GDB continue through breakpoint.",
        "files": {
            path.name: digest(path)
            for path in [
                root / "engines.csv",
                root / "engines.json",
                BASE / "cpu.csv",
                BASE / "demo3.json",
            ]
        },
        "results": {},
    }
    if (root / "repeats.csv").exists():
        result["files"]["repeats.csv"] = digest(root / "repeats.csv")
    for key in ("preCpuPct", "meanCpuPct", "peakCpuPct"):
        values = [float(row[key]) for row in rows]
        require(all(0 <= v <= 100 for v in values), "Invalid host load")
        result[key] = [min(values), max(values)]
    for target, workloads in IMAGES.items():
        table = result["results"][target] = {}
        for name in workloads:
            entry = table[name] = {}
            for engine in ("interpreter", "jit", "musashi", "unicorn", "qemu"):
                if engine == "interpreter" and name == "demo3":
                    continue
                if (
                    engine == "unicorn"
                    and target == ORIGINAL
                    and name in IMAGES[COMPAT]
                ):
                    entry[engine] = {"error": "UC_ERR_EXCEPTION during setup"}
                    continue
                series = [
                    r
                    for r in all_rows
                    if (r["target"], r["workload"], r["engine"])
                    == (target, name, engine)
                ]
                full = name == "demo3"
                require(
                    [int(r["pass"]) for r in series] == list(range(1 if full else 8)),
                    f"Missing or duplicate passes for {target} {name} {engine}",
                )
                for r in series:
                    validate(name, r)
                seconds = [float(r["seconds"]) for r in series]
                load = float(series[0]["meanCpuPct"])
                require(
                    all(float(r["meanCpuPct"]) == load for r in series),
                    "Inconsistent host load",
                )
                entry[engine] = (
                    {
                        "seconds": seconds[0],
                        "framesPerSecond": round(2134 / seconds[0], 3),
                    }
                    if full
                    else {
                        "firstMs": round(1000 * seconds[0], 3),
                        "warmMs": round(1000 * statistics.median(seconds[3:]), 3),
                    }
                )
                entry[engine]["meanCpuPct"] = load
    return result


if __name__ == "__main__":
    print(json.dumps(comparison(Path(sys.argv[1])), indent=2))

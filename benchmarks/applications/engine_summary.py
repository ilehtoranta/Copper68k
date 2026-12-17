"""Join the published Copper68k baseline and engine passes after checking coverage and outputs."""

import json
import statistics
import sys
from pathlib import Path

from compare import COMPAT, IMAGES, ORIGINAL, PIN, validate
from run import digest
from summarize import host_stats, read, require, summary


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


def comparison(root, baseline_root=None):
    baseline_root = baseline_root or root
    baseline = summary(baseline_root)
    info = json.loads((root / "engines.json").read_text())
    verify_info(info)
    # 20 short series, six complete timedemos. The original Copper68k runs are separate.
    rows = read(root / "engines.csv", 166)
    original = read(baseline_root / "cpu.csv", 64)
    all_rows = rows + [
        dict(row, target=ORIGINAL)
        for row in [*original, dict(baseline["fullDemo"], workload="demo3")]
    ]
    result = {
        "host": baseline["host"],
        "release": baseline["release"],
        "date": baseline["date"],
        "protocol": "Times in milliseconds for passes 0 and median of 3-7. DEMO3 is a single fresh process. QEMU includes GDB continue through breakpoint.",
        "files": {
            path.name: digest(path)
            for path in [
                root / "engines.csv",
                root / "engines.json",
                baseline_root / "cpu.csv",
                baseline_root / "demo3.json",
            ]
        },
        "results": {},
    }
    result.update(host_stats(all_rows))
    if root.resolve() == baseline_root.resolve():
        require(info["driver"] == baseline["fullDemo"]["driver"], "Driver mismatch")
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
    print(json.dumps(comparison(*map(Path, sys.argv[1:])), indent=2))

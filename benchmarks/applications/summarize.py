"""Independently verify and summarize saved measurements with no guest media."""

import csv
import json
import math
import statistics
import sys
from datetime import datetime
from pathlib import Path

from run import HERE, INPUTS, OUTPUT, REPLAYS, acceptable, digest


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def read(path, count):
    with path.open(newline="", encoding="utf-8") as stream:
        rows = list(csv.DictReader(stream))
    require(len(rows) == count, f"Unexpected row count in {path}")
    return rows


def host_stats(rows):
    for row in rows:
        require(acceptable(row), "Host load exceeds idle protocol")
        require(
            datetime.fromisoformat(row["started"]).tzinfo is not None
            and int(row["rejectedRuns"]) >= 0,
            "Missing run telemetry",
        )
    stats = {}
    for key in ("preCpuPct", "meanCpuPct", "peakCpuPct"):
        values = [float(r[key]) for r in rows]
        stats[key] = [min(values), max(values)]
    return stats


def summary(root):
    hashes = json.loads((root / "hashes.json").read_text())
    for key, value in json.loads((HERE / "inputs.json").read_text()).items():
        require(hashes[key] == value, f"Input mismatch for {key}")
    samples = read(root / "cpu.csv", 64)
    runs = read(root / "replays.csv", 10)
    fields = read(root / "fields.csv", 11750)
    result = {
        "release": "Copper68k 1.5.36",
        "date": samples[0]["started"][:10],
        "host": "Ryzen 5 5600X, Windows 11 Home x64 build 26300, Balanced, affinity 0xC00, normal priority, DOTNET_PROCESSOR_COUNT=2",
        "protocol": "Copper68k Windows application suite v2, idle host",
        "programs": "MC68040, Ocs68040JitMaxSpeed, .NET 11.0.0. One fresh process per engine and workload. Pass 0 is first, passes 1 and 2 warm up, passes 3 through 7 contribute to the median. Setup excluded.",
        "machine": "PAL OCS 68000, .NET 10, headless CopperScreen 9b0d8ab1. Five runs per workload with 250 warmup fields. Medians of run statistics. Real time uses 50 fields per second.",
        "cpu": {},
        "replays": {},
    }
    for name in INPUTS:
        item = result["cpu"][name] = {}
        for engine in ("interpreter", "jit"):
            series = [
                r for r in samples if r["workload"] == name and r["engine"] == engine
            ]
            require(
                [int(r["pass"]) for r in series] == list(range(8)),
                f"Incomplete {name}/{engine}",
            )
            require(
                [r["phase"] for r in series]
                == ["first", "warmup", "warmup"] + ["measured"] * 5,
                "Unexpected measurement phases",
            )
            for r in series:
                require(
                    (int(r["size"]), r["sha256"]) == OUTPUT[name],
                    "Incorrect application output",
                )
                require(0 < float(r["seconds"]) < 600, "Invalid wall time")
                require(
                    0 <= int(r["fallback"]) <= int(r["instructions"]),
                    "Invalid fallback count",
                )
                if name == "doom":
                    require(
                        (r["startTic"], r["endTic"]) == ("1", "36"),
                        "Wrong demo interval",
                    )
            item[engine] = {
                "firstMs": round(1000 * float(series[0]["seconds"]), 3),
                "warmMs": round(
                    1000 * statistics.median(float(r["seconds"]) for r in series[3:]), 3
                ),
            }
            if engine == "jit":
                count = sum(int(r["instructions"]) for r in series[3:])
                fallback = sum(int(r["fallback"]) for r in series[3:])
                item[engine]["nonFallbackPct"] = round(100 * (1 - fallback / count), 2)
        item["speedRatio"] = round(
            item["interpreter"]["warmMs"] / item["jit"]["warmMs"], 3
        )
    for name, (start, n, *expected) in REPLAYS.items():
        series = [r for r in runs if r["workload"] == name]
        require(
            [int(r["trial"]) for r in series] == list(range(1, 6)), "Missing replay"
        )
        for r in series:
            require(
                [r[k] for k in ("cycle", "cpu", "hardware", "output")] == expected,
                "Replay mismatch",
            )
            subset = [
                v for v in fields if v["workload"] == name and v["trial"] == r["trial"]
            ]
            require(
                int(r["fields"]) == n
                and [int(v["field"]) for v in subset]
                == list(range(start + 251, start + 251 + n)),
                "Missing or out-of-order fields",
            )
            times = [float(v["ms"]) for v in subset]
            require(all(0 < x < 600000 for x in times), "Invalid field duration")
            elapsed = math.fsum(times) / 1000
            stats = {
                "seconds": elapsed,
                "fieldsPerSecond": n / elapsed,
                "realTime": n / 50 / elapsed,
                "medianMs": statistics.median(times),
                "p99Ms": sorted(times)[math.ceil(0.99 * n) - 1],
                "over20ms": sum(x > 20 for x in times),
            }
            for key, value in stats.items():
                require(
                    math.isclose(float(r[key]), value),
                    "Incorrect replay statistic " + key,
                )
        result["replays"][name] = {
            key: round(statistics.median(float(r[key]) for r in series), 3)
            for key in ("fieldsPerSecond", "realTime", "medianMs", "p99Ms")
        }
        result["replays"][name]["over20ms"] = sum(int(r["over20ms"]) for r in series)
    result["files"] = {
        file: digest(root / file)
        for file in ("cpu.csv", "replays.csv", "fields.csv", "hashes.json")
    }
    demo = json.loads((root / "demo3.json").read_text())
    require(
        demo["sha256"]
        == "51cc6263bbadaecf80f8d95c519c4e88ea46ca036d0a8a4efee10e2e9f229aae"
        and demo["image"]
        == "d7ceeb74cc8024b53ba2e4aefb64df43436a7e07cc2fb601ef46eb031f70648d"
        and demo["core"] == hashes["core_net11"]
        and demo["iwad"] == hashes["doom"]
        and (demo["engine"], demo["pass"], demo["startTic"], demo["endTic"])
        == ("jit", 0, 0, 2134)
        and 0 < demo["seconds"] < 600
        and math.isclose(demo["framesPerSecond"], 2134 / demo["seconds"]),
        "Unexpected DEMO3 result",
    )
    result["files"]["demo3.json"] = digest(root / "demo3.json")
    result.update(host_stats([*samples, *runs, demo]))
    result["fullDemo"] = demo
    return result


if __name__ == "__main__":
    print(json.dumps(summary(Path(sys.argv[1])), indent=2))

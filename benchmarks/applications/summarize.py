"""Independently verify and summarize saved measurements with no guest media."""
import csv
import json
import math
from pathlib import Path
import statistics
import sys
from run import INPUTS, OUTPUT, REPLAYS, HERE, digest


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def read(path, count):
    with path.open(newline="", encoding="utf-8") as stream:
        rows = list(csv.DictReader(stream))
    require(len(rows) == count, f"Unexpected row count in {path}")
    return rows


def summary(root):
    hashes = json.loads((root / "hashes.json").read_text())
    for key, value in json.loads((HERE / "inputs.json").read_text()).items():
        require(hashes[key] == value, f"Input mismatch for {key}")
    samples = read(root / "cpu.csv", 64)
    runs = read(root / "replays.csv", 10)
    fields = read(root / "fields.csv", 11750)
    result = {"cpu": {}, "replays": {}}
    for name in INPUTS:
        item = result["cpu"][name] = {}
        for engine in ("interpreter", "jit"):
            series = [r for r in samples if r["workload"] == name and r["engine"] == engine]
            require([int(r["pass"]) for r in series] == list(range(8)), f"Incomplete {name}/{engine}")
            require([r["phase"] for r in series] == ["first", "warmup", "warmup"] + ["measured"]*5,
                    "Unexpected measurement phases")
            for r in series:
                require((int(r["size"]), r["sha256"]) == OUTPUT[name], "Incorrect application output")
                require(0 < float(r["seconds"]) < 600, "Invalid wall time")
                require(0 <= int(r["fallback"]) <= int(r["instructions"]), "Invalid fallback count")
                if name == "doom":
                    require((r["startTic"], r["endTic"]) == ("1", "36"), "Wrong demo interval")
            item[engine] = dict(
                firstMs=round(1000*float(series[0]["seconds"]), 3),
                warmMs=round(1000*statistics.median(float(r["seconds"]) for r in series[3:]), 3))
            if engine == "jit":
                count = sum(int(r["instructions"]) for r in series[3:])
                fallback = sum(int(r["fallback"]) for r in series[3:])
                item[engine]["nonFallbackPct"] = round(100*(1-fallback/count), 2)
        item["speedRatio"] = round(item["interpreter"]["warmMs"]/item["jit"]["warmMs"], 3)
    for name, (start, n, *expected) in REPLAYS.items():
        series = [r for r in runs if r["workload"] == name]
        require([int(r["trial"]) for r in series] == list(range(1, 6)), "Missing replay")
        for r in series:
            require([r[k] for k in ("cycle", "cpu", "hardware", "output")] == expected, "Replay mismatch")
            subset = [v for v in fields if v["workload"] == name and v["trial"] == r["trial"]]
            require(int(r["fields"]) == n and [int(v["field"]) for v in subset] ==
                    list(range(start+251, start+251+n)), "Missing or out-of-order fields")
            times = [float(v["ms"]) for v in subset]
            require(all(0 < x < 600000 for x in times), "Invalid field duration")
            elapsed = math.fsum(times)/1000
            stats = dict(seconds=elapsed, fieldsPerSecond=n/elapsed, realTime=n/50/elapsed,
                         medianMs=statistics.median(times), p99Ms=sorted(times)[math.ceil(.99*n)-1],
                         over20ms=sum(x > 20 for x in times))
            for key, value in stats.items():
                require(math.isclose(float(r[key]), value), "Incorrect replay statistic " + key)
        result["replays"][name] = {key:round(statistics.median(float(r[key]) for r in series), 3)
                                   for key in ("fieldsPerSecond", "realTime", "medianMs", "p99Ms")}
        result["replays"][name]["over20ms"] = sum(int(r["over20ms"]) for r in series)
    for key in ("preCpuPct", "meanCpuPct", "peakCpuPct"):
        values = [float(r[key]) for r in samples+runs]
        require(all(0 <= x <= 100 for x in values), "Invalid host load")
        result[key] = [min(values), max(values)]
    result["files"] = {file:digest(root/file) for file in ("cpu.csv", "replays.csv", "fields.csv", "hashes.json")}
    return result


if __name__ == "__main__":
    print(json.dumps(summary(Path(sys.argv[1])), indent=2))

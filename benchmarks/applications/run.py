"""Measure the Copper68k application suite on Windows. Run in the private build directory."""

import argparse
import csv
import ctypes
import hashlib
import itertools
import json
import math
import os
import statistics
import subprocess
import time
from datetime import datetime
from pathlib import Path

HERE = Path(__file__).resolve().parent
RUNNER = Path("instrumented/CopperMod.Amiga.Lightweight.Runner.dll")
WORKLOAD = Path(
    "screen/CopperMod.Amiga.Lightweight.Runner/Workloads/lotus2-kickstart13-checkpoint-night-v1.json"
)
CPU = Path("cpu/Copper68k.Benchmarks.dll")
INPUTS = {
    "unpack": "inputs/block.lz4",
    "jpeg": "doc/en/jpeg.jpeg",
    "mixer": "mod/songs/elysium.mod",
    "doom": "pure/doom1.wad",
}
OUTPUT = {
    "unpack": (
        262144,
        "018b873e6204acf1fa21fef724372a2f97ff004ecdfd63f1cf2cb3cf6ec03c16",
    ),
    "jpeg": (
        187500,
        "eef1a9692f2a08d20f6666bea4eec89b492aafcb46ab154c8f2ff1075056cec5",
    ),
    "mixer": (
        176400,
        "5463926d4fee7bb189ee246b89dc40b2c38a01523a729da629fa77a0189000d5",
    ),
    "doom": (64000, "fe33d91bb416b2b9a5fb0e89007e5f2913c1483336db4da3109eab7db71d07eb"),
}
# Field before warmup, timed field count, and final fingerprints from diagnostic replays.
REPLAYS = {
    "desktop": (
        800,
        1350,
        "339955200",
        "0x90BE8FF5D1C2BF66",
        "0x929BB38926BFA9A7",
        "0x57ABE95358CB32F1",
    ),
    "lotus": (
        12000,
        1000,
        "1882671198",
        "0x44D521424EEC39C9",
        "0xD10AE7547D72F4C7",
        "0x1A5501A7A2159CE9",
    ),
}


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def validate_inputs(args):
    files = {
        "core_net11": CPU.with_name("Copper68k.dll"),
        "core_net10": RUNNER.with_name("Copper68k.dll"),
        "desktop_rom": Path("inputs/desktop.rom"),
        "desktop_disk": Path("inputs/CopperBench.adf"),
        "lotus_rom": args.kick,
        "lotus_disk": args.lotus,
        **INPUTS,
        **{name + "_image": Path("output") / (name + ".bin") for name in INPUTS},
    }
    hashes = {key: digest(path) for key, path in files.items()}
    for key, path in [
        ("desktop_script", HERE / "desktop.json"),
        ("lotus_script", WORKLOAD),
    ]:
        hashes[key] = hashlib.sha256(
            path.read_bytes().replace(b"\r\n", b"\n")
        ).hexdigest()
    expected = json.loads((HERE / "inputs.json").read_text())
    for key, actual in hashes.items():
        if actual != expected[key]:
            raise ValueError(f"{key} does not match the reference run")
    return hashes


def ticks():
    idle, kernel, user = [ctypes.c_ulonglong() for _ in range(3)]
    if not ctypes.windll.kernel32.GetSystemTimes(
        *map(ctypes.byref, (idle, kernel, user))
    ):
        raise ctypes.WinError()
    return idle.value, kernel.value + user.value


def load(a, b):
    if b[1] <= a[1]:
        raise RuntimeError("Host telemetry unavailable")
    return round(100 * (1 - (b[0] - a[0]) / (b[1] - a[1])), 2)


PREFLIGHT_LIMIT = 5
MEAN_LIMIT = 25
PEAK_LIMIT = 45


def wait_idle():
    """Wait for three consecutive two-second windows on a quiet machine."""
    windows = []
    prev = ticks()
    while len(windows) < 3:
        time.sleep(2)
        cur = ticks()
        usage = load(prev, cur)
        if usage <= PREFLIGHT_LIMIT:
            windows.append(usage)
        else:
            windows.clear()
        prev = cur
    return max(windows), prev


def acceptable(row):
    return (
        0 <= float(row["preCpuPct"]) <= PREFLIGHT_LIMIT
        and 0 <= float(row["meanCpuPct"]) <= MEAN_LIMIT
        and 0 <= float(row["peakCpuPct"]) <= PEAK_LIMIT
    )


def run(cmd):
    rejected = 0
    while True:
        lines, telemetry = attempt(cmd)
        if acceptable(telemetry):
            return lines, {**telemetry, "rejectedRuns": rejected}
        print("Discarding busy run", telemetry, flush=True)
        rejected += 1


def attempt(cmd):
    idle_load, prev = wait_idle()
    started = datetime.now().astimezone().isoformat(timespec="seconds")
    begin = prev
    readings = []
    with subprocess.Popen(
        cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True
    ) as proc:
        try:
            for i in range(600):
                try:
                    output, _ = proc.communicate(timeout=1)
                    break
                except subprocess.TimeoutExpired:
                    cur = ticks()
                    readings.append(load(prev, cur))
                    prev = cur
            else:
                raise TimeoutError("600-second run limit exceeded")
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.communicate()
    if proc.returncode:
        raise RuntimeError(output[-1500:])
    active = load(begin, ticks())
    return output.splitlines(), {
        "started": started,
        "preCpuPct": idle_load,
        "meanCpuPct": active,
        "peakCpuPct": max(readings or [active]),
    }


def replay_cmd(name, args):
    cmd = ["dotnet", RUNNER, "--chip-ram-kib", "512"]
    if name == "desktop":
        return cmd + [
            "--rom",
            "inputs/desktop.rom",
            "--disk",
            "inputs/CopperBench.adf",
            "--slow-ram-kib",
            "0",
            "--input-script",
            HERE / "desktop.json",
        ]
    return cmd + [
        "--rom",
        args.kick,
        "--disk",
        args.lotus,
        "--slow-ram-kib",
        "512",
        "--input-script",
        WORKLOAD,
    ]


def checkpoint(name, args):
    dest = Path("output") / (name + ".state")
    cmd = replay_cmd(name, args) + [
        "--warmup",
        "0",
        "--frames",
        str(REPLAYS[name][0]),
        "--save-state",
        dest,
    ]
    subprocess.run(cmd, check=True, timeout=600, stdout=subprocess.DEVNULL)


def replay(name, args, trial):
    start, n, *expected = REPLAYS[name]
    cmd = replay_cmd(name, args) + [
        "--warmup",
        "250",
        "--frames",
        str(n),
        "--load-state",
        Path("output") / (name + ".state"),
    ]
    lines, telemetry = run(cmd)
    (report,) = [s for s in lines if s.startswith("engine=")]
    fields = dict(x.split("=", 1) for x in report.split() if "=" in x)
    keys = ["cycle", "cpu", "hardware", "output"]
    if (
        [fields[k] for k in keys] != expected
        or fields["unsupported"] != "none"
        or fields["pcm"] != "real"
        or int(fields["completed"]) != start + 250 + n
        or fields["executionMode"] != "Interpreter"
        or int(fields["frames"]) != n
    ):
        raise ValueError(report)
    (raw,) = [s for s in lines if s.startswith("FIELD_ENDS ")]
    _, freq, ends = raw.split()
    ends = [0, *map(int, ends.split(","))]
    durations = [(v - u) * 1000 / int(freq) for u, v in itertools.pairwise(ends)]
    if len(durations) != n or min(durations) <= 0:
        raise ValueError("Invalid field samples")
    seconds = ends[-1] / int(freq)
    result = dict(
        workload=name,
        trial=trial,
        fields=n,
        seconds=seconds,
        fieldsPerSecond=n / seconds,
        realTime=n / 50 / seconds,
        medianMs=statistics.median(durations),
        p99Ms=sorted(durations)[math.ceil(0.99 * n) - 1],
        over20ms=sum(t > 20 for t in durations),
        **{k: fields[k] for k in keys},
        **telemetry,
    )
    return result, [
        {"workload": name, "trial": trial, "field": start + 251 + i, "ms": t}
        for i, t in enumerate(durations)
    ]


def cpu(name, engine):
    lines, telemetry = run(
        [
            "dotnet",
            CPU,
            "--application",
            Path("output") / (name + ".bin"),
            INPUTS[name],
            engine,
            "8",
        ]
    )
    if len(lines) != 8:
        raise ValueError(lines)
    rows = []
    for i, line in enumerate(lines):
        row = json.loads(line)
        if (
            (row["size"], row["sha256"]) != OUTPUT[name]
            or row["engine"] != engine
            or row["pass"] != i
            or not 0 < row["seconds"] < 600
            or not 0 <= row["fallback"] <= row["instructions"]
            or (name == "doom" and (row["startTic"], row["endTic"]) != (1, 36))
        ):
            raise ValueError(row)
        rows.append(
            dict(
                workload=name,
                phase="first" if i == 0 else "warmup" if i < 3 else "measured",
                **row,
                **telemetry,
            )
        )
    return rows


def append(path, rows):
    new = not path.exists()
    with path.open("a", encoding="utf8", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=rows[0].keys(), lineterminator="\n")
        if new:
            writer.writeheader()
        writer.writerows(rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kick", type=Path)
    parser.add_argument("lotus", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument(
        "--prepare",
        action="store_true",
        help="Create both checkpoints before measurement",
    )
    args = parser.parse_args()
    hashes = validate_inputs(args)
    os.environ["DOTNET_PROCESSOR_COUNT"] = "2"
    kernel = ctypes.windll.kernel32
    if not kernel.SetProcessAffinityMask(ctypes.c_void_p(-1), ctypes.c_size_t(0xC00)):
        raise ctypes.WinError()
    args.out.mkdir()
    if args.prepare:
        for name in REPLAYS:
            checkpoint(name, args)
    for name in REPLAYS:
        hashes[name + "_checkpoint"] = digest(Path("output") / (name + ".state"))
    for name, path in [
        ("runner", RUNNER),
        ("engine", RUNNER.with_name("CopperMod.Amiga.Lightweight.dll")),
        ("driver", CPU),
    ]:
        hashes[name] = digest(path)
    (args.out / "hashes.json").write_text(
        json.dumps(hashes, indent=2) + "\n", encoding="utf-8", newline="\n"
    )
    for idx, name in enumerate(INPUTS):
        for engine in ["jit", "interpreter"] if idx % 2 else ["interpreter", "jit"]:
            rows = cpu(name, engine)
            print(
                name,
                engine,
                statistics.median(r["seconds"] for r in rows[3:]),
                rows[0]["meanCpuPct"],
                flush=True,
            )
            append(args.out / "cpu.csv", rows)
    for trial in range(1, 6):
        for name in list(REPLAYS) if trial % 2 else reversed(REPLAYS):
            row, times = replay(name, args, trial)
            print(name, trial, row["fieldsPerSecond"], row["meanCpuPct"], flush=True)
            append(args.out / "replays.csv", [row])
            append(args.out / "fields.csv", times)


if __name__ == "__main__":
    main()

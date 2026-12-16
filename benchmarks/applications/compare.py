"""Measure additional engines in the private build directory on Windows x64."""

import argparse
import csv
import ctypes
import hashlib
import json
import statistics
import subprocess
import sys
import time
from pathlib import Path

from run import CPU, HERE, INPUTS, OUTPUT, append, digest, load, run, ticks

ORIGINAL = "m68040"
COMPAT = "m68000"
DEMO_SHA = "51cc6263bbadaecf80f8d95c519c4e88ea46ca036d0a8a4efee10e2e9f229aae"
EXPECTED = {**OUTPUT, "demo3": (64000, DEMO_SHA)}
PIN = json.loads((HERE / "inputs.json").read_text())
IMAGES = {
    ORIGINAL: {
        **{k: PIN[k + "_image"] for k in INPUTS},
        "demo3": "d7ceeb74cc8024b53ba2e4aefb64df43436a7e07cc2fb601ef46eb031f70648d",
    },
    COMPAT: {
        "mixer": "879cb8f84a901de0fc7f0d3badf3ad0d1ef3b073fd0c6f2143a405b5331d3b70",
        "doom": "78ef42c3fde252fb52fdb5c39634c1858e813a928e39573968c5bc738eaf6ec1",
        "demo3": "f726b3ed0285139743c777985b94eb99c9b082c0b110721af059a55291ca57fc",
    },
}


def validate(name, row):
    if (int(row["size"]), row["sha256"]) != EXPECTED[name] or not 0 < float(
        row["seconds"]
    ) < 600:
        raise ValueError(f"Incorrect time or output for {name}: {row}")
    if (int(row["startTic"]), int(row["endTic"])) != {
        "demo3": (0, 2134),
        "doom": (1, 36),
    }.get(name, (0, 0)):
        raise ValueError(f"Incorrect ticks for {name}: {row}")


def paths(target, name):
    key = "doom" if name == "demo3" else name
    image = Path("output" if target == ORIGINAL else "compat") / (name + ".bin")
    source = Path(INPUTS[key])
    if digest(image) != IMAGES[target][name] or digest(source) != PIN[key]:
        raise ValueError(f"Wrong image or input for {name}")
    return image, source


def metadata(qemu):
    import unicorn

    version = subprocess.check_output([qemu, "--version"], text=True).splitlines()[0]
    commit = subprocess.check_output(
        ["git", "-C", "musashi", "rev-parse", "HEAD"], text=True
    ).strip()
    if (
        commit != "313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd"
        or unicorn.__version__ != "2.1.4"
    ):
        raise ValueError("Unexpected Musashi or Unicorn version")
    failures = []
    for name in IMAGES[COMPAT]:
        cmd = [
            sys.executable,
            HERE / "adapters.py",
            ORIGINAL,
            name,
            "unicorn",
            "1",
            qemu,
        ]
        failure = json.loads(subprocess.check_output(cmd, text=True, timeout=60))
        if failure.get("error") != "UC_ERR_EXCEPTION":
            raise ValueError(f"{name} now runs on Unicorn, update coverage")
        failures.append(failure)
    return {
        "images": IMAGES,
        "musashi": commit,
        "reference": digest("output/ref.exe"),
        "unicorn": unicorn.__version__,
        "unicornLibrary": digest(Path(unicorn.__file__).parent / "lib/unicorn.dll"),
        "qemu": version,
        "qemuExecutable": digest(qemu),
        "driver": digest(CPU),
        "core": digest(CPU.with_name("Copper68k.dll")),
        "exceptions": failures,
    }


def measure(target, name, engine, qemu):
    image, source = paths(target, name)
    count = 1 if name == "demo3" else 8
    if engine in ("jit", "interpreter"):
        if digest(CPU.with_name("Copper68k.dll")) != PIN["core_net11"]:
            raise ValueError("Unexpected Copper68k DLL")
        command = ["dotnet", CPU, "--application", image, source, engine, str(count)]
    elif engine == "musashi":
        dump = Path("output/measured.pcm-or-pixels")
        command = [Path("output/ref.exe").resolve(), image, source, dump, str(count)]
    else:
        command = [
            sys.executable,
            HERE / "adapters.py",
            target,
            name,
            engine,
            str(count),
            qemu,
        ]
    # Avoid starting during sustained background builds. Include actual CPU load in the CSV.
    for _ in range(60 if engine in ("jit", "interpreter") else 10):
        start = ticks()
        time.sleep(2)
        if load(start, ticks()) < (15 if engine in ("jit", "interpreter") else 25):
            break
    lines, telemetry = run(command)
    if len(lines) != count:
        raise ValueError(lines)
    results = []
    if engine == "musashi":
        buf = dump.read_bytes()
        if len(buf) != count * EXPECTED[name][0]:
            raise ValueError("Invalid Musashi dump")
    for idx, line in enumerate(lines):
        if engine == "musashi":
            seconds, size, first, last = line.split()
            n = int(size)
            row = {
                "seconds": float(seconds),
                "size": n,
                "startTic": int(first),
                "endTic": int(last),
                "sha256": hashlib.sha256(buf[idx * n : (idx + 1) * n]).hexdigest(),
            }
        else:
            row = json.loads(line)
            if row["pass"] != idx or row["engine"] != engine:
                raise ValueError(row)
        validate(name, row)
        results.append(
            {
                "target": target,
                "workload": name,
                "engine": engine,
                "pass": idx,
                **{
                    k: row[k]
                    for k in ("seconds", "size", "sha256", "startTic", "endTic")
                },
                **telemetry,
            }
        )
    return results


def key(row):
    return row["target"], row["workload"], row["engine"]


def retry_busy(root, qemu):
    # Repeat whole series based only on host telemetry. Keep the original in engines.csv.
    retry = root / "repeats.csv"
    if retry.exists():
        raise FileExistsError(retry)
    with (root / "engines.csv").open(newline="", encoding="utf-8") as f:
        busy = [
            key(r)
            for r in csv.DictReader(f)
            if r["pass"] == "0" and float(r["meanCpuPct"]) > 60
        ]
    for target, name, engine in busy:
        print("Repeating", target, name, engine, flush=True)
        rows = measure(target, name, engine, qemu)
        print("Mean host CPU", rows[0]["meanCpuPct"], flush=True)
        append(retry, rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("out", type=Path)
    parser.add_argument("qemu", type=Path)
    parser.add_argument(
        "--group", choices=["all", "copper", "external", "repeat"], default="all"
    )
    args = parser.parse_args()
    if not ctypes.windll.kernel32.SetProcessAffinityMask(
        ctypes.c_void_p(-1), ctypes.c_size_t(0xC00)
    ):
        raise ctypes.WinError()
    args.out.mkdir(exist_ok=True)
    if args.group == "repeat":
        retry_busy(args.out, args.qemu.resolve())
        sys.exit(0)
    if args.group != "copper":
        info = metadata(args.qemu.resolve())
        with (args.out / "engines.json").open("x", encoding="utf-8", newline="\n") as f:
            print(json.dumps(info, indent=2), file=f)
    for target, workloads in IMAGES.items():
        for name in workloads:
            engines = []
            if target == COMPAT and args.group != "external":
                engines = ["jit"] if name == "demo3" else ["jit", "interpreter"]
            if args.group != "copper":
                engines += ["musashi", "qemu"]
                if target == COMPAT or name in ("unpack", "jpeg"):
                    engines.append("unicorn")
            for engine in engines:
                print(target, name, engine, flush=True)
                rows = measure(target, name, engine, args.qemu.resolve())
                print(
                    statistics.median(r["seconds"] for r in (rows[3:] or rows)),
                    rows[0]["preCpuPct"],
                    rows[0]["meanCpuPct"],
                    flush=True,
                )
                append(args.out / "engines.csv", rows)

"""Compare two Release benchmark DLLs against Unicorn on the same host."""
import argparse
import ctypes
import csv
import hashlib
from pathlib import Path
import statistics
import subprocess
import tempfile

import run


def copper_sample(dll, path, priority):
    result = subprocess.check_output(
        ["dotnet", dll, "--compare-image", path, "JitM68040", str(run.COUNT)],
        text=True, creationflags=priority
    ).split()
    return float(result[0]), *map(int, result[1:])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--trials", type=int, default=9)
    parser.add_argument("--above-normal", action="store_true", help="Windows only, for all engines")
    args = parser.parse_args()
    priority = 0
    if args.above_normal:
        priority = subprocess.ABOVE_NORMAL_PRIORITY_CLASS
        kernel = ctypes.windll.kernel32
        kernel.GetCurrentProcess.restype = ctypes.c_void_p
        kernel.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        if not kernel.SetPriorityClass(kernel.GetCurrentProcess(), priority):
            raise ctypes.WinError()
    builds = {"baseline": args.baseline, "candidate": args.candidate}
    engines = [*builds, "Unicorn"]
    with tempfile.TemporaryDirectory() as temp, args.output.open("x", newline="") as out:
        path = Path(temp) / "guest.bin"
        writer = csv.writer(out, lineterminator="\n")
        writer.writerow(["trial", "workload", "engine", "instructions", "seconds",
                         "pc", "d0", "d1", "ram_80000", "guest_sha256"])
        samples = {}
        for trial in range(args.trials):
            for memory in (bool(trial % 2), not bool(trial % 2)):
                workload = "ram" if memory else "register"
                image = run.program(memory)
                path.write_bytes(image)
                first = trial % len(engines)
                for engine in engines[first:] + engines[:first]:
                    seconds, *state = (run.unicorn_sample(image) if engine == "Unicorn"
                                       else copper_sample(builds[engine], path, priority))
                    expected = [0x101C, 0, 0 if memory else run.ITERATIONS,
                                run.ITERATIONS if memory else 0]
                    if state != expected or seconds <= 0:
                        raise ValueError((engine, workload, seconds, state, expected))
                    writer.writerow([trial + 1, workload, engine, run.COUNT, seconds, *state,
                                     hashlib.sha256(image).hexdigest()])
                    out.flush()
                    samples.setdefault((workload, engine), []).append(run.COUNT / seconds / 1e6)
            print(f"Completed trial {trial + 1}", flush=True)
        for key, rates in samples.items():
            print(*key, f"{statistics.median(rates):.1f} MIPS ({min(rates):.1f}-{max(rates):.1f})")


if __name__ == "__main__":
    main()

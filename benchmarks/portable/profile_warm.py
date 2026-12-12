"""Sample a resident portable JIT worker after warmup, independently of timing runs."""
import argparse
import csv
import json
from pathlib import Path
import subprocess

from measure import VALIDATE, digest, worker_process


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=Path)
    parser.add_argument("image", type=Path)
    parser.add_argument("reference", type=Path, help="Paired CSV with interpreter results for this image")
    parser.add_argument("output", type=Path, help="New .nettrace file")
    parser.add_argument("--tool", default="dotnet-trace")
    args = parser.parse_args()
    if args.output.exists() or args.output.suffix != ".nettrace":
        parser.error("Choose an unused .nettrace output")
    sha = digest(args.image.read_bytes())
    with args.reference.open(newline="") as stream:
        ref = next(r for r in csv.DictReader(stream)
                   if r["engine"] == "interpreter" and r["image_sha256"] == sha)
    words = [int(x, 16) for x in ref["words"].split()]
    iterations = int(ref["iterations"])
    VALIDATE[ref["workload"]](words, iterations)
    priority = getattr(subprocess, "ABOVE_NORMAL_PRIORITY_CLASS", 0)
    with worker_process(args.dll, args.image, iterations, "jit", int(ref["instructions"]), priority) as (pid, run):
        def checked_run():
            row = run()
            fields = ("pc", "sp", "cycles", "instructions", "ram", "state")
            if row["words"] != words or any(str(row[key]) != ref[key] for key in fields):
                raise ValueError(f"Interpreter mismatch {row}")
            return row

        # Do not let a process with a persistent unsupported instruction wait forever.
        idle = 0
        for passes in range(1, 65):
            idle = idle + 1 if checked_run()["installs"] == 0 else 0
            if passes >= 16 and idle >= 2:
                break
        else:
            raise RuntimeError("Translation did not settle within 64 passes")

        command = [args.tool, "collect", "-p", str(pid), "--profile", "dotnet-sampled-thread-time",
                   "--format", "Speedscope", "--output", str(args.output), "--duration", "00:00:00:08"]
        installs = samples = 0
        fallbacks = []
        with subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL) as trace:
            while trace.poll() is None:
                row = checked_run()
                samples += 1
                installs += row["installs"]
                fallbacks.append(row["fallback"])
            if trace.returncode:
                raise subprocess.CalledProcessError(trace.returncode, command)
        print(json.dumps(dict(warmups=passes, runs=samples, installs=installs,
                              min_fallback=min(fallbacks), max_fallback=max(fallbacks))))


if __name__ == "__main__":
    main()

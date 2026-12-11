"""Compare two Release builds using the published guest images and state checks."""
import argparse
import csv
import hashlib
import pathlib
import subprocess
import tempfile

from run import COUNT, ITERATIONS, program


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("baseline", type=pathlib.Path, help="Baseline benchmark DLL")
    parser.add_argument("candidate", type=pathlib.Path, help="Candidate benchmark DLL")
    parser.add_argument("output", type=pathlib.Path)
    args = parser.parse_args()
    builds = {"baseline": args.baseline.resolve(), "candidate": args.candidate.resolve()}
    hashes = {name: hashlib.sha256(dll.with_name("Copper68k.dll").read_bytes()).hexdigest()
              for name, dll in builds.items()}
    with args.output.open("x", newline="") as output, tempfile.TemporaryDirectory() as temp:
        writer = csv.writer(output, lineterminator="\n")
        writer.writerow(["trial", "workload", "build", "instructions", "seconds",
                         "pc", "d0", "d1", "ram_80000", "guest_sha256", "core_sha256"])
        for trial in range(7):
            workloads = ["register", "ram"] if trial % 2 == 0 else ["ram", "register"]
            order = ["baseline", "candidate"] if trial % 2 == 0 else ["candidate", "baseline"]
            for workload in workloads:
                memory = workload == "ram"
                image = program(memory)
                file = pathlib.Path(temp) / "guest.bin"
                file.write_bytes(image)
                expected = [0x1000 + len(image) - 2, 0,
                            0 if memory else ITERATIONS, ITERATIONS if memory else 0]
                for build in order:
                    result = subprocess.check_output(
                        ["dotnet", builds[build], "--compare-image", file,
                         "InterpreterM68040", str(COUNT)], text=True).strip().split()
                    seconds = float(result[0])
                    state = list(map(int, result[1:]))
                    if state != expected or seconds <= 0:
                        raise ValueError((build, workload, seconds, state, expected))
                    print(trial + 1, workload, build, seconds, flush=True)
                    writer.writerow([trial + 1, workload, build, COUNT, seconds, *state,
                                     hashlib.sha256(image).hexdigest(), hashes[build]])
                    output.flush()


if __name__ == "__main__":
    main()

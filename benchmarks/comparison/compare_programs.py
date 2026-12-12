"""Rotate two default MC68040 interpreter builds and Musashi on identical guests."""
import argparse
import contextlib
import csv
import json
from pathlib import Path
import subprocess
import sys
import tempfile

from run import build_musashi

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "portable"))
from measure import VALIDATE, command, digest, read_line, worker


@contextlib.contextmanager
def musashi_worker(exe, image, iterations):
    with subprocess.Popen([exe, image, str(iterations)], text=True,
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE) as child:
        try:
            if read_line(child) != "ready":
                raise ValueError("Musashi warmup failed")

            def sample():
                child.stdin.write("run\n")
                child.stdin.flush()
                seconds, *words = read_line(child).split()
                return dict(seconds=float(seconds), words=list(map(int, words)))

            yield sample
        finally:
            child.stdin.close()


def compare(args, exe, name, iterations, writer):
    image = args.images / (name + ".bin")
    sha = digest(image.read_bytes())
    if sha != json.loads(image.with_suffix(".json").read_text())["sha256"]:
        raise ValueError("Guest image differs from manifest")
    reference = json.loads(subprocess.check_output(
        command(args.baseline, image, iterations, "discover-040", 0), text=True, timeout=300))
    validate = VALIDATE[name]
    validate(reference["words"], iterations)
    instructions = reference["instructions"]
    with contextlib.ExitStack() as stack:
        engines = {label: stack.enter_context(worker(
            dll, image, iterations, "interpreter-040", instructions, 0))
            for label, dll in [("baseline", args.baseline), ("candidate", args.candidate)]}
        engines["musashi"] = stack.enter_context(musashi_worker(exe, image, iterations))
        labels = list(engines)
        for trial in range(7):
            first = trial % len(labels)
            for label in labels[first:] + labels[:first]:
                row = engines[label]()
                validate(row["words"], iterations)
                # The native worker checks return PC and stack before reporting.
                fields = ["words"] if label == "musashi" else [
                    "pc", "sp", "words", "instructions", "cycles", "ram", "state"]
                if row["seconds"] <= 0 or any(row[k] != reference[k] for k in fields):
                    raise ValueError((name, trial, label, row))
                print(name, trial + 1, label, row["seconds"], flush=True)
                writer.writerow([name, trial + 1, label, iterations, row["seconds"],
                                 row.get("instructions"), row.get("cycles"), sha,
                                 " ".join(f"{word:08X}" for word in row["words"])])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("baseline", "candidate", "musashi", "images", "output"):
        parser.add_argument(key, type=Path)
    args = parser.parse_args()
    if digest(args.baseline.read_bytes()) != digest(args.candidate.read_bytes()):
        parser.error("Use identical benchmark drivers with the two Copper68k builds")
    with tempfile.TemporaryDirectory() as temp:
        exe = build_musashi(args.musashi.resolve(), Path(temp), portable=True)
        with args.output.open("x", newline="") as stream:
            writer = csv.writer(stream, lineterminator="\n")
            writer.writerow(["workload", "trial", "engine", "iterations", "seconds",
                             "instructions", "cycles", "guest_sha256", "words"])
            compare(args, exe, "dhrystone", 25000, writer)
            compare(args, exe, "coremark", 16, writer)


if __name__ == "__main__":
    main()

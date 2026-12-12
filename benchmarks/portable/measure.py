"""Cross-engine measurements for the Copper68k flat-RAM benchmark guests."""
import argparse
import contextlib
import csv
import hashlib
import json
from pathlib import Path
import statistics
import struct
import subprocess
import time

import unicorn
from unicorn.m68k_const import UC_CPU_M68K_M68040, UC_M68K_REG_PC, UC_M68K_REG_A7

import dhrystone
from coremark import prepare as coremark

VALIDATE = {"dhrystone": dhrystone.validate, "coremark": coremark.validate}


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def command(dll, image, iterations, mode, budget):
    return ["dotnet", str(dll), "--portable", str(image), str(iterations), mode, str(budget)]


def read_line(worker):
    line = worker.stdout.readline().strip()
    if not line:
        raise RuntimeError(f"Benchmark worker exited ({worker.wait()})")
    return line


@contextlib.contextmanager
def worker_process(dll, image, iterations, mode, budget, priority):
    with subprocess.Popen(command(dll, image, iterations, mode, budget),
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          text=True, creationflags=priority) as child:
        try:
            if read_line(child) != "ready":
                raise ValueError("Unexpected warmup response")

            def sample():
                child.stdin.write("run\n")
                child.stdin.flush()
                return json.loads(read_line(child))

            yield child.pid, sample
        finally:
            child.stdin.close()


@contextlib.contextmanager
def worker(dll, image, iterations, mode, budget, priority):
    with worker_process(dll, image, iterations, mode, budget, priority) as (_, sample):
        yield sample


def unicorn_worker(image, iterations):
    cpu = unicorn.Uc(unicorn.UC_ARCH_M68K, unicorn.UC_MODE_BIG_ENDIAN)
    cpu.ctl_set_cpu_model(UC_CPU_M68K_M68040)
    cpu.mem_map(0, 1 << 20)
    cpu.mem_write(0x1000, image.read_bytes())
    cpu.mem_write(0x81000, struct.pack(">I", iterations))
    initial = cpu.context_save()
    # Ignore code during reset to retain translated blocks. The build aligns
    # mutable sections to the next page, whose address is in the manifest.
    data = json.loads(image.with_suffix(".json").read_text())["data_start"]
    frozen = bytes(cpu.mem_read(data, (1 << 20) - data))

    def sample(warm=False):
        cpu.context_restore(initial)
        cpu.mem_write(data, frozen)
        start = time.perf_counter()
        cpu.emu_start(0x1000, 0x100C, timeout=60_000_000 if warm else 0)
        elapsed = time.perf_counter() - start
        return dict(seconds=elapsed, pc=cpu.reg_read(UC_M68K_REG_PC),
                    sp=cpu.reg_read(UC_M68K_REG_A7),
                    words=list(struct.unpack(">32I", cpu.mem_read(0x80000, 128))))

    for _ in range(2):
        if sample(warm=True)["pc"] != 0x100C:
            raise TimeoutError("Unicorn did not reach guest return")
    return sample


def run(args, workload, iterations, writer, stream):
    image = args.images / (workload + ".bin")
    sha = digest(image.read_bytes())
    if sha != json.loads(image.with_suffix(".json").read_text())["sha256"]:
        raise ValueError("Image differs from build manifest")
    reference = json.loads(subprocess.check_output(
        command(args.candidate, image, iterations, "discover", 0), text=True, timeout=300))
    validate = VALIDATE[workload]
    print(workload, "reference", reference, flush=True)
    validate(reference["words"], iterations)
    budget = reference["instructions"]
    priority = 0
    if args.above_normal:
        import ctypes
        priority = subprocess.ABOVE_NORMAL_PRIORITY_CLASS
        kernel = ctypes.windll.kernel32
        kernel.GetCurrentProcess.restype = ctypes.c_void_p
        kernel.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        if not kernel.SetPriorityClass(kernel.GetCurrentProcess(), priority):
            raise ctypes.WinError()
    rates = {}
    with contextlib.ExitStack() as stack:
        engines = {}
        jits = [("baseline", args.baseline, "jit"), ("candidate", args.candidate, "jit")]
        if args.candidate_first:
            jits.reverse()
        for label, dll, mode in [("interpreter", args.candidate, "interpreter"), *jits]:
            if label == "baseline" and args.no_baseline:
                continue
            engines[label] = stack.enter_context(worker(dll, image, iterations, mode, budget, priority))
        if not args.copper_only:
            engines["unicorn"] = unicorn_worker(image, iterations)
        labels = list(engines)
        for trial in range(args.trials):
            first = trial % len(labels)
            for label in labels[first:] + labels[:first]:
                row = engines[label]()
                validate(row["words"], iterations)
                required = ["words", "pc", "sp"]
                if label != "unicorn":
                    required += ["instructions", "cycles", "ram", "state"]
                for key in required:
                    if row[key] != reference[key]:
                        raise ValueError((workload, label, key, reference[key], row[key]))
                if row["seconds"] <= 0:
                    raise ValueError("Non-positive measurement")
                row.update(trial=trial + 1, engine=label, workload=workload,
                           iterations=iterations, image_sha256=sha)
                row["words"] = " ".join(f"{word:08X}" for word in row["words"])
                writer.writerow(row)
                stream.flush()
                rates.setdefault(label, []).append(row["seconds"])
            print(workload, "trial", trial + 1, flush=True)
    for label, times in rates.items():
        print(workload, label, "median seconds", statistics.median(times), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("baseline", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("images", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--trials", type=int, default=8)
    parser.add_argument("--dhrystone", type=int, default=5000)
    parser.add_argument("--coremark", type=int, default=5)
    parser.add_argument("--above-normal", action="store_true")
    parser.add_argument("--candidate-first", action="store_true", help="Reverse JIT worker order without relabeling results")
    parser.add_argument("--copper-only", action="store_true", help="Omit Unicorn for unsupported guest instructions")
    parser.add_argument("--no-baseline", action="store_true", help="Exclude a known-invalid historical JIT")
    args = parser.parse_args()
    if args.trials < 1 or min(args.dhrystone, args.coremark) < 0 or not (args.dhrystone or args.coremark):
        parser.error("Choose positive trials and at least one workload")
    if digest(args.candidate.read_bytes()) != digest(args.baseline.read_bytes()):
        parser.error("Use the same benchmark DLL in both runtime directories")
    with args.output.open("x", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=[
            "workload", "trial", "engine", "iterations", "seconds", "instructions", "cycles",
            "allocated", "fallback", "installs", "pc", "sp", "state", "ram", "words", "image_sha256"
        ], lineterminator="\n")
        writer.writeheader()
        for workload in VALIDATE:
            iterations = getattr(args, workload)
            if iterations:
                run(args, workload, iterations, writer, stream)


if __name__ == "__main__":
    main()

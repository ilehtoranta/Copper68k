"""Run from a Windows x64 checkout. See README.md for pinned dependencies."""
import argparse
import csv
import hashlib
import pathlib
import struct
import subprocess
import sys
import tempfile
import time

from unicorn import Uc, UC_ARCH_M68K, UC_MODE_BIG_ENDIAN
from unicorn.m68k_const import (UC_CPU_M68K_M68040, UC_M68K_REG_PC,
                                UC_M68K_REG_D0, UC_M68K_REG_D1)

from qemu_m68k import sample as qemu_sample

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[1]
MUSASHI = "313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd"
ITERATIONS = 20_000_000
COUNT = 3 * ITERATIONS + 5
ENGINES = ["InterpreterM68040", "JitM68040", "Musashi", "Unicorn"]


def program(memory):
    # MOVE.L #iterations,D0 | MOVEQ #0,D1 | MOVEA.L #$80000,A0 | CLR.L (A0)
    # loop: ADDQ.L #1,D1 or (A0) | SUBQ.L #1,D0 | BNE.S loop
    # MOVE.L D1,$90000 (completion marker) | BRA.S *
    words = [0x203c, ITERATIONS >> 16, ITERATIONS & 65535, 0x7200, 0x207c, 8, 0,
             0x4290, 0x5290 if memory else 0x5281, 0x5380, 0x66fa, 0x23c1, 9, 0, 0x60fe]
    return struct.pack(">" + "H" * len(words), *words)


def unicorn_sample(image):
    cpu = Uc(UC_ARCH_M68K, UC_MODE_BIG_ENDIAN)
    cpu.ctl_set_cpu_model(UC_CPU_M68K_M68040)
    cpu.mem_map(0, 1 << 20)
    cpu.mem_write(0x1000, image)
    end = 0x1000 + len(image) - 2
    for _ in range(2):
        start = time.perf_counter()
        cpu.emu_start(0x1000, end)
        elapsed = time.perf_counter() - start
    return (elapsed, cpu.reg_read(UC_M68K_REG_PC), cpu.reg_read(UC_M68K_REG_D0),
            cpu.reg_read(UC_M68K_REG_D1), int.from_bytes(cpu.mem_read(0x80000, 4), "big"))


def build_musashi(src, tmp, portable=False):
    if subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=src, text=True).strip() != MUSASHI:
        raise ValueError("Check out the documented Musashi revision")
    cc = [sys.executable, "-m", "ziglang", "cc", "-O3"]
    gen = tmp / "m68kmake.exe"
    subprocess.run([*cc, src / "m68kmake.c", "-o", gen], check=True)
    subprocess.run([gen, tmp, src / "m68k_in.c"], check=True)
    exe = tmp / ("musashi-portable.exe" if portable else "musashi.exe")
    flags = ["-DM68K_MONITOR_PC=1", "-DCOPPER68K_PORTABLE"] if portable else []
    subprocess.run([*cc, *flags, "-DLSB_FIRST", "-I", tmp, "-I", src, HERE / "musashi.c",
                    src / "m68kcpu.c", tmp / "m68kops.c", src / "softfloat/softfloat.c",
                    "-o", exe], check=True)
    return exe


def build(src, tmp):
    exe = build_musashi(src, tmp)
    subprocess.run(["dotnet", "build", "Copper68k.Benchmarks", "-c", "Release"], cwd=ROOT, check=True)
    return exe


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("musashi", type=pathlib.Path)
    parser.add_argument("output", type=pathlib.Path)
    parser.add_argument("--qemu", type=pathlib.Path, help="Optional qemu-system-m68k executable")
    args = parser.parse_args()
    dll = ROOT / "Copper68k.Benchmarks/bin/Release/net11.0/Copper68k.Benchmarks.dll"
    with tempfile.TemporaryDirectory() as temp:
        tmp = pathlib.Path(temp)
        exe = build(args.musashi.resolve(), tmp)
        engines = ENGINES + (["QEMU-TCG-system"] if args.qemu else [])
        rows = []
        for trial in range(7):
            for workload in (["register", "ram"] if trial % 2 == 0 else ["ram", "register"]):
                memory = workload == "ram"
                image = program(memory)
                file = tmp / "guest.bin"
                file.write_bytes(image)
                start = trial % len(engines)
                for engine in engines[start:] + engines[:start]:
                    if engine == "Unicorn":
                        seconds, *state = unicorn_sample(image)
                    elif engine == "QEMU-TCG-system":
                        seconds, *state = qemu_sample(args.qemu.resolve(), file)
                    else:
                        cmd = ([exe, file] if engine == "Musashi" else
                               ["dotnet", dll, "--compare-image", file, engine, str(COUNT)])
                        result = subprocess.check_output(cmd, text=True).strip().split()
                        seconds = float(result[0])
                        state = list(map(int, result[1:]))
                    expected = [0x1000 + len(image) - 2, 0, 0 if memory else ITERATIONS,
                                ITERATIONS if memory else 0]
                    if state != expected or seconds <= 0:
                        raise ValueError((engine, workload, seconds, state, expected))
                    print(trial + 1, workload, engine, seconds, flush=True)
                    rows.append([trial + 1, workload, engine, COUNT, seconds, *state,
                                 hashlib.sha256(image).hexdigest()])
        with args.output.open("x", newline="") as output:
            writer = csv.writer(output, lineterminator="\n")
            writer.writerow(["trial", "workload", "engine", "instructions", "seconds",
                             "pc", "d0", "d1", "ram_80000", "guest_sha256"])
            writer.writerows(rows)


if __name__ == "__main__":
    main()

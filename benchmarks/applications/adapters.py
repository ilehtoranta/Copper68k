"""One child per application. Emit validated pass data or a precise failed-setup record."""

import hashlib
import json
import socket
import struct
import subprocess
import sys
import time
from pathlib import Path

from compare import COMPAT, EXPECTED, ORIGINAL, paths
from run import process_seconds

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "comparison"))
from qemu_m68k import _command, _connect

# PCs immediately after each successful mailbox store, and the first mutable page.
# Only used with the exact binaries pinned and verified by paths().
LAYOUT = {
    ORIGINAL: {
        "unpack": (0x1012, 0x105C, 0x2000),
        "jpeg": (0x111E, 0x11AE, 0x3000),
        "mixer": (0x106C, 0x10A2, 0x4000),
        "doom": (0x2F8B8, 0x2F90E, 0x37000),
        "demo3": (0x2F892, 0x2F90C, 0x37000),
    },
    COMPAT: {
        "mixer": (0x106C, 0x10A2, 0x4000),
        "doom": (0x31A92, 0x31AE8, 0x39000),
        "demo3": (0x31A6C, 0x31AE6, 0x39000),
    },
}


def emit(engine, k, seconds, first, last, buf, **extra):
    print(
        json.dumps(
            {
                "engine": engine,
                "pass": k,
                "seconds": seconds,
                "size": len(buf),
                "startTic": first,
                "endTic": last,
                "sha256": hashlib.sha256(buf).hexdigest(),
                **extra,
            }
        )
    )


def output(name, read):
    state, flag, a, n, first, last = struct.unpack(">6I", read(0x804, 24))
    if state != 2 or flag != 1 or n != EXPECTED[name][0] or a + n > 1 << 24:
        raise ValueError(f"Bad mailbox for {name}: {state:x}, {a:x}, {n}")
    return (
        first,
        last,
        b"".join(read(a + j, min(1536, n - j)) for j in range(0, n, 1536)),
    )


def unicorn_run(target, name, count):
    from unicorn import UC_ARCH_M68K, UC_ERR_EXCEPTION, UC_MODE_BIG_ENDIAN, Uc, UcError
    from unicorn.m68k_const import (
        UC_CPU_M68K_M68040,
        UC_M68K_REG_A7,
        UC_M68K_REG_PC,
        UC_M68K_REG_SR,
    )

    image_path, source_path = paths(target, name)
    ready, done, data = LAYOUT[target][name]
    cpu = Uc(UC_ARCH_M68K, UC_MODE_BIG_ENDIAN)
    cpu.ctl_set_cpu_model(UC_CPU_M68K_M68040)
    cpu.mem_map(0, 1 << 24)
    cpu.reg_write(UC_M68K_REG_SR, 0x2700)
    cpu.reg_write(UC_M68K_REG_A7, 0xFFF000)
    initial = cpu.context_save()
    image = image_path.read_bytes()
    source = source_path.read_bytes()
    cpu.mem_write(0x1000, image)
    cpu.mem_write(0xB00000, source)
    ram = bytes(cpu.mem_read(data, (1 << 24) - data))
    for k in range(count):
        if k:
            cpu.context_restore(initial)
            cpu.mem_write(data, ram)
        cpu.mem_write(0x800, struct.pack(">I", len(source)) + bytes(28))
        try:
            cpu.emu_start(0x1000, ready, timeout=30000000)
        except UcError as e:
            if e.errno != UC_ERR_EXCEPTION:
                raise
            pc = cpu.reg_read(UC_M68K_REG_PC)
            print(
                json.dumps(
                    {
                        "target": target,
                        "workload": name,
                        "engine": "unicorn",
                        "phase": "setup",
                        "error": "UC_ERR_EXCEPTION",
                        "pc": hex(pc),
                        "bytes": cpu.mem_read(pc, 8).hex(),
                    }
                )
            )
            return
        if (
            cpu.reg_read(UC_M68K_REG_PC) != ready
            or int.from_bytes(cpu.mem_read(0x804, 4), "big") != 1
        ):
            raise RuntimeError("Unicorn setup failed")
        cpu.mem_write(0x808, struct.pack(">I", 1))
        start = time.perf_counter()
        cpu.emu_start(ready, done)
        seconds = time.perf_counter() - start
        if cpu.reg_read(UC_M68K_REG_PC) != done:
            raise RuntimeError("Unicorn did not complete")
        emit("unicorn", k, seconds, *output(name, cpu.mem_read))


def qemu_run(target, name, count, exe):
    ready, done, data = LAYOUT[target][name]
    image, source = paths(target, name)
    with socket.socket() as locator:
        locator.bind(("127.0.0.1", 0))
        port = locator.getsockname()[1]
    command = [
        exe,
        "-M",
        "virt",
        "-cpu",
        "m68040",
        "-accel",
        "tcg",
        "-m",
        "32M",
        "-nodefaults",
        "-display",
        "none",
        "-serial",
        "none",
        "-monitor",
        "none",
        "-S",
        "-gdb",
        f"tcp:127.0.0.1:{port}",
    ]
    for base in (0, 1 << 24):
        command.extend(
            [
                "-device",
                f"loader,file={image.as_posix()},addr={base + 0x1000:#x},force-raw=on",
                "-device",
                f"loader,file={source.as_posix()},addr={base + 0xB00000:#x},force-raw=on",
            ]
        )
    with subprocess.Popen(command) as child:
        try:
            with _connect(child, port) as sock, sock.makefile("rb") as stream:
                sock.settimeout(180)
                sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

                def send(req):
                    return _command(sock, stream, req)

                def check(req):
                    resp = send(req)
                    if resp != "OK":
                        raise RuntimeError((req, resp))

                def read(addr, n):
                    block = bytes.fromhex(send(f"m{addr:x},{n:x}"))
                    if len(block) != n:
                        raise RuntimeError("short read")
                    return block

                def resume(pc):
                    check(f"Z1,{pc:x},2")
                    t = time.perf_counter()
                    stop = send("c")
                    dt = time.perf_counter() - t
                    check(f"z1,{pc:x},2")
                    if (
                        not stop.startswith(("S05", "T05"))
                        or int(send("p11"), 16) != pc
                    ):
                        raise RuntimeError((stop, pc, send("p11")))
                    return dt

                # Outside timing, copy the writable pages back from the upper 16 MiB.
                # move.l (a0)+,(a1)+ / subq.l #1,d0 / bne.s -6 / bra.s *
                check("M900,8:22d8538066fa60fe")
                for i in range(count):
                    if i:
                        check("P11=00000900")
                        check(f"P8={data + 0x1000000:08x}")
                        check(f"P9={data:08x}")
                        check(f"P0={(0x1000000 - data) // 4:08x}")
                        resume(0x906)
                    check("P10=00002700")
                    for reg in range(15):
                        check(f"P{reg:x}=00000000")
                    check("Pf=00fff000")
                    check("P11=00001000")
                    check(f"M800,20:{source.stat().st_size:08x}" + "00" * 28)
                    resume(ready)
                    if read(0x804, 4) != struct.pack(">I", 1):
                        raise RuntimeError("setup")
                    check("M808,4:00000001")
                    before = process_seconds(child)
                    seconds = resume(done)
                    cpu = process_seconds(child) - before
                    emit("qemu", i, seconds, *output(name, read), processCpuSeconds=cpu)
        finally:
            child.terminate()


if __name__ == "__main__":
    target, name, engine, count, exe = sys.argv[1:]
    if engine == "qemu":
        qemu_run(target, name, int(count), exe)
    elif engine == "unicorn":
        unicorn_run(target, name, int(count))
    else:
        raise ValueError(engine)

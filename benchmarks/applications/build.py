"""Build the freestanding MC68040 application images with the portable suite toolchain."""

import argparse
import hashlib
import os
import subprocess
from pathlib import Path

HERE = Path(__file__).resolve().parent


def digest(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def compile_guest(gcc, name, files, flags, target, folder):
    def tool(which):
        return gcc.with_name(gcc.name.replace("gcc", which))

    def rel(p):
        return Path(os.path.relpath(p)).as_posix()

    args = [
        target,
        "-msoft-float",
        "-O2",
        "-fwrapv",
        "-fno-strict-aliasing",
        "-ffreestanding",
        "-fno-builtin",
        "-ffunction-sections",
        "-fdata-sections",
        "-fno-common",
    ]
    objects = []
    for src in [
        HERE / ("doom.c" if name == "demo3" else name + ".c"),
        *files,
        HERE.parent / "portable/runtime.c",
    ]:
        stem = folder + "/" + name + "-" + src.stem
        subprocess.run(
            [gcc, *args, *flags, "-S", rel(src), "-o", stem + ".s"], check=True
        )
        subprocess.run([tool("as"), target, stem + ".s", "-o", stem + ".o"], check=True)
        objects.append(stem + ".o")
    version = subprocess.check_output([gcc, "-dumpfullversion"], text=True).strip()
    lib = gcc.parent.parent / "lib/gcc/m68k-elf" / version / "m68000/libgcc.a"
    stem = folder + "/" + name
    subprocess.run(
        [
            tool("ld"),
            "--gc-sections",
            "-T",
            rel(HERE / "guest.ld"),
            *objects,
            lib.as_posix(),
            "-o",
            stem + ".elf",
        ],
        check=True,
    )
    subprocess.run(
        [tool("objcopy"), "-O", "binary", stem + ".elf", stem + ".bin"], check=True
    )
    print(name, digest(Path(stem + ".bin")))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gcc", type=Path)
    parser.add_argument("names", nargs="*")
    parser.add_argument(
        "--compat", action="store_true", help="Build shared -m68000 images in compat/"
    )
    args = parser.parse_args()
    target, folder = ("-m68000", "compat") if args.compat else ("-m68040", "output")
    Path(folder).mkdir(exist_ok=True)
    specs = {
        "doom": ([], ["-Ipure"]),
        "demo3": ([], ["-Ipure", "-DCOMPLETE_DEMO"]),
        "unpack": (
            [Path("lz4/lib/lz4.c")],
            [
                "-Ilz4/lib",
                "-DLZ4_FREESTANDING=1",
                "-DLZ4_memcpy=memcpy",
                "-DLZ4_memmove=memmove",
                "-DLZ4_memset=memset",
                "-include",
                "string.h",
            ],
        ),
        "jpeg": ([Path("src/tjpgd.c")], ["-Isrc"]),
        "mixer": ([Path("hxc/hxcmod.c")], ["-Ihxc", "-DHXCMOD_BIGENDIAN_MACHINE"]),
    }
    for name in args.names or specs:
        compile_guest(args.gcc.resolve(), name, *specs[name], target, folder)

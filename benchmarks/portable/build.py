"""Cross-compile the integer workloads. No compiler installation is performed."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess

from coremark import prepare as coremark
import dhrystone

HERE = Path(__file__).resolve().parent


def build(gcc, root, name, sources, flags, revision, target_cpu):
    def tool(command):
        return gcc.with_name(gcc.name.replace("gcc", command))

    target = root / name
    elf = target.with_suffix(".elf")
    image = target.with_suffix(".bin")
    # Keep translation units separate, with no link-time optimization.
    def relative(path):
        return Path(os.path.relpath(path)).as_posix()

    # The relocatable Windows distribution supplies prefixed binutils only.
    # This MSYS compiler also needs forward slashes for quoted includes.
    options = ["-m" + target_cpu, "-msoft-float", "-O2", "-ffreestanding", "-fno-builtin",
               "-ffunction-sections", "-fdata-sections", "-fno-common"]
    for flag in flags:
        if flag not in options:
            options.append("-I" + relative(flag[2:]) if flag.startswith("-I") else flag)
    objects = []
    for src in [*sources, HERE / "runtime.c"]:
        prefix = root / (name + "-" + src.stem)
        assembly, obj = relative(prefix.with_suffix(".s")), relative(prefix.with_suffix(".o"))
        subprocess.run([gcc, *options, "-S", relative(src), "-o", assembly], check=True)
        subprocess.run([tool("as"), "-m" + target_cpu, assembly, "-o", obj], check=True)
        objects.append(obj)
    libraries = []
    if target_cpu == "68000":
        # The original 68000 has no 32-bit multiply/divide instructions.
        version = subprocess.check_output([gcc, "-dumpfullversion"], text=True).strip()
        lib = gcc.parent.parent / "lib" / "gcc" / "m68k-elf" / version / "m68000" / "libgcc.a"
        libraries.append(relative(lib))
    subprocess.run([tool("ld"), "--gc-sections", "-u", "guest_main", "-T", relative(HERE / "guest.ld"),
                    *objects, *libraries, "-o", relative(elf)], check=True)
    subprocess.run([tool("objcopy"), "-O", "binary", relative(elf), relative(image)], check=True)
    symbols = subprocess.check_output([tool("nm"), relative(elf)], text=True)
    data = next(int(line.split()[0], 16) for line in symbols.splitlines() if line.endswith(" data_start"))
    binary = image.read_bytes()
    entry = int.from_bytes(binary[8:12], "big")
    if (binary[:8].hex() != "2e7c000f00004eb9" or binary[12:14].hex() != "60fe" or
            not 0x100e <= entry < min(data, 0x1000 + len(binary)) or entry % 2):
        raise ValueError(f"{name}: unexpected entry code")
    manifest = dict(workload=name, upstream_revision=revision, data_start=data,
                    compiler=subprocess.check_output([gcc, "--version"], text=True).splitlines()[0],
                    options=[f for f in options if not f.startswith("-I")],
                    sha256=hashlib.sha256(binary).hexdigest().upper(), size=len(binary))
    target.with_suffix(".json").write_text(json.dumps(manifest, indent=2) + "\n")
    print(manifest, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gcc", type=Path)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--target", choices=["68000", "68040"], default="68000")
    args = parser.parse_args()
    root = args.directory.resolve()
    root.mkdir(exist_ok=True, parents=True)
    gcc = args.gcc.resolve()
    dest = root / args.target
    dest.mkdir(exist_ok=True)
    build(gcc, dest, "dhrystone", *dhrystone.prepare(root), dhrystone.REVISION, args.target)
    build(gcc, dest, "coremark", *coremark.prepare(root / "coremark"), coremark.UPSTREAM_REVISION, args.target)


if __name__ == "__main__":
    main()

"""Stage the pinned upstream code and inputs in a NEW private working directory."""

import argparse
import hashlib
import shutil
import subprocess
import sys
import urllib.request
import zipfile
from pathlib import Path

import lz4.block
from run import HERE, INPUTS, OUTPUT, digest

PINS = {
    "pure": ("Daivuk/PureDOOM", "355cfbd16fac119718879239336ee2ea408886bd"),
    "lz4": ("lz4/lz4", "b7952af8d23654a776a65745efa0f5f92216d7f9"),
    "hxc": ("jfdelnero/HxCModPlayer", "cb5c9f586b61eacc3b6f038f2129db9fb9a1e08e"),
    "mod": ("rombankzero/pocketmod", "33ac2ba2f7c57aad0944a359e04bde5b2668470d"),
    "musashi": ("kstenerud/Musashi", "313ebf1bd9f4d0d93341eb5ce21fd8a119e9dbdd"),
}
SCREEN = "9b0d8ab139cd0366f43a98ccb18498534f8dd707"


def stage_screen(screen):
    subprocess.run(
        [
            "git",
            "-C",
            screen,
            "archive",
            "--output",
            Path("screen.zip").resolve(),
            SCREEN,
        ],
        check=True,
    )
    with zipfile.ZipFile("screen.zip") as archive:
        archive.extractall("screen")
    subprocess.run([sys.executable, HERE / "instrument.py", "screen"], check=True)


def inputs(screen, desktop):
    Path("inputs").mkdir()
    for folder, (project, revision) in PINS.items():
        subprocess.run(["git", "init", "-q", folder], check=True)
        subprocess.run(
            [
                "git",
                "-C",
                folder,
                "fetch",
                "-q",
                "--depth=1",
                f"https://github.com/{project}.git",
                revision,
            ],
            check=True,
        )
        subprocess.run(
            ["git", "-C", folder, "checkout", "-q", "--detach", revision], check=True
        )
    if screen:
        stage_screen(screen)
    urllib.request.urlretrieve(
        "https://elm-chan.org/fsw/tjpgd/arc/tjpgd3.zip", "jpg.zip"
    )
    if (
        digest("jpg.zip")
        != "052fe3efbc9a8be29f31597ad009c5b51a4f6905878eb28569e0ab3d46d0c013"
    ):
        raise ValueError("Unexpected TJpgDec archive")
    with zipfile.ZipFile("jpg.zip") as archive:
        for path in [
            "src/tjpgd.c",
            "src/tjpgd.h",
            "src/tjpgdcnf.h",
            "doc/en/jpeg.jpeg",
        ]:
            archive.extract(path)
    text = Path("pure/PureDOOM.h").read_bytes().replace(b"\r\n", b"\n")[:262144]
    if hashlib.sha256(text).hexdigest() != OUTPUT["unpack"][1]:
        raise ValueError("Unexpected source text")
    Path(INPUTS["unpack"]).write_bytes(lz4.block.compress(text, store_size=False))
    if not desktop:
        return
    rom = (desktop / "CopperStart-DesktopExtension.rom").read_bytes() + (
        desktop / "CopperStart-DiskBoot.rom"
    ).read_bytes()
    Path("inputs/desktop.rom").write_bytes(rom)
    shutil.copyfile(desktop / "CopperBench.adf", "inputs/CopperBench.adf")


def reference():
    cc = [sys.executable, "-m", "ziglang", "cc", "-O3"]
    subprocess.run([*cc, "musashi/m68kmake.c", "-o", "output/m68kmake.exe"], check=True)
    subprocess.run(
        [Path("output/m68kmake.exe").resolve(), "output", "musashi/m68k_in.c"],
        check=True,
    )
    subprocess.run(
        [
            *cc,
            "-DLSB_FIRST",
            "-Ioutput",
            "-Imusashi",
            HERE / "reference.c",
            "musashi/m68kcpu.c",
            "output/m68kops.c",
            "musashi/softfloat/softfloat.c",
            "-o",
            "output/ref.exe",
        ],
        check=True,
    )
    for name, file in {**INPUTS, "demo3": INPUTS["doom"]}.items():
        out = Path("output") / (name + ".ref")
        subprocess.run(
            [Path("output/ref.exe").resolve(), out.with_suffix(".bin"), file, out],
            check=True,
            timeout=90,
        )
        expected = (
            (64000, "51cc6263bbadaecf80f8d95c519c4e88ea46ca036d0a8a4efee10e2e9f229aae")
            if name == "demo3"
            else OUTPUT[name]
        )
        if (out.stat().st_size, digest(out)) != expected:
            raise ValueError("Musashi disagrees on " + name)
        print(name, digest(out))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("gcc", type=Path)
    parser.add_argument("screen", type=Path, nargs="?")
    parser.add_argument("desktop", type=Path, nargs="?")
    args = parser.parse_args()
    if bool(args.screen) != bool(args.desktop):
        parser.error("Supply both replay paths or omit both for CPU-only preparation")
    inputs(args.screen, args.desktop)
    subprocess.run([sys.executable, HERE / "build.py", args.gcc], check=True)
    reference()

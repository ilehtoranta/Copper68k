"""Run one full shareware DEMO3 in a new MC68040 JIT process, with no priming pass."""

import argparse
import ctypes
import json
import os
from pathlib import Path

from run import CPU, HERE, INPUTS, digest, run


def timedemo(driver):
    pinned = json.loads((HERE / "inputs.json").read_text())
    image = Path("output/demo3.bin")
    data = Path(INPUTS["doom"])
    ref = Path("output/demo3.ref")
    core = driver.with_name("Copper68k.dll")
    if (
        digest(image)
        != "d7ceeb74cc8024b53ba2e4aefb64df43436a7e07cc2fb601ef46eb031f70648d"
        or digest(ref)
        != "51cc6263bbadaecf80f8d95c519c4e88ea46ca036d0a8a4efee10e2e9f229aae"
    ):
        raise ValueError("Unexpected demo or Musashi output")
    if digest(core) != pinned["core_net11"] or digest(data) != pinned["doom"]:
        raise ValueError("Unexpected core or IWAD")
    if not ctypes.windll.kernel32.SetProcessAffinityMask(
        ctypes.c_void_p(-1), ctypes.c_size_t(0xC00)
    ):
        raise ctypes.WinError()
    os.environ["DOTNET_PROCESSOR_COUNT"] = "2"
    lines, telemetry = run(["dotnet", driver, "--application", image, data, "jit", "1"])
    row = json.loads(lines[0])
    if (
        len(lines) != 1
        or row["engine"] != "jit"
        or row["pass"] != 0
        or (row["startTic"], row["endTic"]) != (0, 2134)
        or row["size"] != 64000
        or not 0 < row["seconds"] < 600
        or row["sha256"] != digest(ref)
    ):
        raise ValueError(row)
    return dict(
        demo="DEMO3",
        framesPerSecond=2134 / row["seconds"],
        driver=digest(driver),
        image=digest(image),
        core=digest(core),
        iwad=digest(data),
        **row,
        **telemetry,
    )


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("result", type=Path)
    parser.add_argument("--driver", type=Path, default=CPU)
    args = parser.parse_args()
    result = timedemo(args.driver)
    with args.result.open("x", encoding="utf-8", newline="\n") as f:
        print(json.dumps(result, indent=2), file=f)
    print(result)

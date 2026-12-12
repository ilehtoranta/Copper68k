"""Prepare pinned upstream CoreMark sources and verify guest result words.

Upstream sources are downloaded into the caller's artifact directory. They are
not copied into Copper68k's source tree.
"""

from __future__ import annotations

import pathlib
import subprocess

UPSTREAM_URL = "https://github.com/eembc/coremark.git"
UPSTREAM_REVISION = "1f483d5b8316753a742cbf5590caf5bd0a4e4777"
DEFAULT_ITERATIONS = 5
PASS_MARKER = 0x434D4F4B
EXPECTED = ((0xE714, 0x1FD7, 0x8E3A), (0xE3C1, 0x0747, 0x8D84))
HOST_FINAL_CRC = {
    5: (0xF24C, 0x6751),
    16: (0xDD50, 0xBF16),
    20: (0x4983, 0xAD38),
}


def prepare(folder: pathlib.Path | str) -> tuple[list[pathlib.Path], list[str]]:
    """Return source paths and C flags for the freestanding m68k build.

    Link with --gc-sections. Link the workspace's common runtime and startup
    objects alongside these sources. The link must expose guest_main.
    """
    folder = pathlib.Path(folder).resolve()
    upstream = folder / "upstream"
    if not upstream.exists():
        folder.mkdir(parents=True, exist_ok=True)
        subprocess.run(["git", "clone", "--filter=blob:none", UPSTREAM_URL,
                        str(upstream)], check=True)
        subprocess.run(["git", "checkout", "--detach", UPSTREAM_REVISION],
                       cwd=upstream, check=True)
    revision = subprocess.check_output(
        ["git", "rev-parse", "HEAD"], cwd=upstream, text=True).strip()
    if revision != UPSTREAM_REVISION:
        raise ValueError(f"CoreMark revision changed: {revision}")
    if subprocess.check_output(["git", "status", "--porcelain"],
                               cwd=upstream, text=True).strip():
        raise ValueError("CoreMark checkout is modified")

    here = pathlib.Path(__file__).resolve().parent
    sources = [here / "guest.c", here / "core_portme.c"] + [upstream / name for name in (
        "core_main.c", "core_list_join.c", "core_matrix.c", "core_state.c",
        "core_util.c")]
    flags = ["-Dmain=upstream_main", f"-I{here}", f"-I{upstream}"]
    return sources, flags


def validate(words: list[int] | tuple[int, ...], iterations: int) -> dict:
    """Check the guest's output at 0x80000 and return parsed CRCs."""
    if len(words) < 12:
        raise ValueError("CoreMark result needs 12 words")
    if words[0] != PASS_MARKER:
        raise ValueError(f"CoreMark completion marker is {words[0]:08x}")
    actual_iterations = iterations or DEFAULT_ITERATIONS
    if words[1] != actual_iterations:
        raise ValueError(f"CoreMark iterations {words[1]} != {actual_iterations}")
    result = {"iterations": actual_iterations, "seed_sets": []}
    for seed, expected in enumerate(EXPECTED):
        offset = 2 + seed * 5
        crcs = tuple(words[offset:offset + 3])
        passed = words[offset + 4]
        if crcs != expected or passed != 1:
            raise ValueError(f"CoreMark seed set {seed}: {crcs}, pass={passed}")
        final = HOST_FINAL_CRC.get(actual_iterations)
        if final and words[offset + 3] != final[seed]:
            raise ValueError(f"CoreMark seed set {seed} final CRC {words[offset + 3]:04x}")
        result["seed_sets"].append({
            "name": "performance" if seed == 0 else "validation",
            "list_crc": crcs[0], "matrix_crc": crcs[1],
            "state_crc": crcs[2], "final_crc": words[offset + 3],
        })
    return result

"""Summarize managed samples on the benchmark thread in a Speedscope capture."""
import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import sys


def managed_functions(profile, frames):
    stack = []
    exclusive = Counter()
    inclusive = Counter()
    previous = 0
    for event in profile["events"]:
        elapsed = event["at"] - previous
        if elapsed and len(stack) >= 2 and frames[stack[-1]] == "CPU_TIME":
            exclusive[frames[stack[-2]]] += elapsed
            for frame in set(stack[:-1]):
                inclusive[frames[frame]] += elapsed
        if event["type"] == "O":
            stack.append(event["frame"])
        elif stack.pop() != event["frame"]:
            raise ValueError("Unbalanced Speedscope stack")
        previous = event["at"]
    return exclusive, inclusive


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("captures", nargs="+", type=Path)
    args = parser.parse_args()
    writer = csv.writer(sys.stdout, lineterminator="\n")
    writer.writerow(["capture", "function", "managed_exclusive_percent", "managed_inclusive_percent"])
    for path in args.captures:
        capture = json.loads(path.read_text(encoding="utf-8"))
        frames = [frame["name"] for frame in capture["shared"]["frames"]]
        for profile in capture["profiles"]:
            exclusive, inclusive = managed_functions(profile, frames)
            if not any("JitStudy.Measure(" in name or "PortableGuest.Run(" in name for name in inclusive):
                continue
            total = exclusive.total()
            for name, duration in exclusive.most_common(15):
                writer.writerow([path.stem, name, f"{100 * duration / total:.2f}", f"{100 * inclusive[name] / total:.2f}"])


if __name__ == "__main__":
    main()

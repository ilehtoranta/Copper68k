"""Add field timing to an isolated, pinned CopperScreen runner checkout only."""

import sys
from pathlib import Path

src = Path(sys.argv[1]) / "CopperMod.Amiga.Lightweight.Runner/Program.cs"
text = src.read_text(encoding="utf-8-sig")
for marker, replace in [
    (
        "var stopwatch = new Stopwatch();",
        "var fieldEnds = new long[frames];\nvar stopwatch = new Stopwatch();",
    ),
    (
        "\n}\nstopwatch.Stop();",
        """
    fieldEnds[frame] = stopwatch.ElapsedTicks;
}
stopwatch.Stop();
Console.WriteLine("FIELD_ENDS " + Stopwatch.Frequency + " " + string.Join(",",fieldEnds));""",
    ),
]:
    if text.count(marker) != 1:
        raise ValueError(f"Unexpected runner source at {marker!r}")
    text = text.replace(marker, replace)
src.write_text(text, encoding="utf-8")

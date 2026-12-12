# MC68040 JIT in Amiga application replays

The [follow-up study](JIT_FALLBACK.md) repeats these replays after
extending guarded Fast RAM loop admission on the MC68040.

CopperScreen's headless Lightweight A500 runner completed SysInfo 4.4's
Speed test and replayed ProTracker 2.3F note entry and pattern playback.
The guarded JIT and the baseline produced matching CPU, chipset and output
fingerprints for each scenario. The large gains on the [register and RAM
loops](JIT_WORKLOADS.md) did not carry over to whole-machine throughput.

All runs used Kickstart 3.1 for A500, PAL OCS, Agnus 8371, Denise 8362,
512 KiB Chip RAM, 512 KiB slow RAM, 8 MiB Fast RAM and the experimental
MC68040 JIT. Its timing model is approximate. Tests ran on a Ryzen 5 5600X
under Windows 11 Home and .NET 10.0.12. Other jobs were active. The
runner and chipset binaries stayed fixed. Only Copper68k.dll varied
between `892c6cd` and the guarded candidate `41ec6cb` in the active runs.
Application media and ROMs remain external.

## SysInfo Speed

The [revised input](../benchmarks/amiga/inputs/sysinfo-speed-target-v1.json)
moves the pointer onto Speed and clicks at field 3850. A separate diagnostic
run showed `COMPUTING SPEED` at field 4000 and a completed comparison panel
by field 4500. The number inside SysInfo describes the guest timing model.
Use the host runner's FPS to compare the cost of emulating that work.

The original 256× clock setting made the active guest test expensive to
emulate. The [four timed pairs](../benchmarks/amiga/results/sysinfo-speed/results.csv)
use 2×, with 3,750 warmup and 1,250 measured fields, alternating build
order. The runner used Above Normal priority, affinity `0xC0` and two
logical processors for .NET. The [metadata](../benchmarks/amiga/results/sysinfo-speed/metadata.json)
identifies the exact inputs and binaries. All eight timed runs matched on
CPU (`0xA58A4C6CF83D88AF`), hardware (`0xD4346E2D423F620C`), output
(`0xBD7B86174AF77CE6`) and cycle 710,403,936.

Median throughput was 25.08 FPS on the baseline and 26.31 on the guarded
candidate. The median of paired candidate/baseline ratios was 1.039×,
ranging from 0.996× to 1.267×. This small sample does not establish a
speed improvement. About 99.6% of the runner's recorded instructions
used interpreter fallback across the full replay. Investigate why so few
instructions entered compiled code before optimizing the arithmetic here.

## ProTracker editor and playback

A [second input script](../benchmarks/amiga/inputs/protracker-edit.json)
moves CopperScreen's editor-v1 keystrokes to fields 1100–1706. A separate
diagnostic capture showed the empty ProTracker editor at field 1000, three
notes in the first channel at field 1300, pattern playback advancing by
field 1500 and a stopped cursor at field 1850. No samples were loaded.
The captured audio buffers were silent. This exercises the editor, timer
and display paths without establishing audible music playback quality.

The [eight timed pairs](../benchmarks/amiga/results/protracker-edit/results.csv)
used 1,000 warmup and 850 measured fields, alternating build order. The
runner used Above Normal priority, affinity `0xC00` and two logical
processors for .NET. See the [run metadata](../benchmarks/amiga/results/protracker-edit/metadata.json).
All 16 executions matched on CPU (`0x68BF76D972F8D6EF`), hardware
(`0xEF99AF20A4149CE4`), output (`0x2102E20C21D6892A`) and cycle
262,784,426. Diagnostic screenshots were captured separately from timing.

Median throughput was 168.24 FPS on the baseline and 167.85 on the
guarded candidate. The median of paired candidate/baseline ratios was
0.993×, ranging from 0.905× to 1.119×. The first four pairs favored the
baseline. Three of the four additional pairs favored the candidate.
These results are consistent with little change on this workload.

## Startup controls

The [original](../benchmarks/amiga/results/initial/results.csv) and
[guarded](../benchmarks/amiga/results/guarded/results.csv) series each
contain three pairs per disk. Both used the 256× setting. The initial core
was `d6da194`. See [initial](../benchmarks/amiga/results/initial/metadata.json)
and [guarded](../benchmarks/amiga/results/guarded/metadata.json) metadata
for the binary and input hashes. These trials preceded the extended
application scenarios.

| Workload | Candidate | Baseline FPS range | Candidate FPS range |
| --- | --- | ---: | ---: |
| SysInfo startup and input to field 3550 | Initial | 23.45–64.42 | 40.42–52.18 |
| ProTracker disk boot to field 500 | Initial | 24.55–32.41 | 17.84–37.67 |
| SysInfo startup and input to field 3550 | Guarded | 26.30–56.43 | 30.92–43.15 |
| ProTracker disk boot to field 500 | Guarded | 42.87–72.05 | 13.73–46.36 |

At field 3550, after 3,000 warmup and 550 measured fields, the original
SysInfo input left the pointer above Speed and the results panel empty.
The ProTracker disk reached an AmigaDOS CLI after 300 warmup and 200
measured fields. Timing order reversed between trials of each scenario.
The host reported 100% CPU use during spot checks. All startup pairs matched
the CPU, hardware and output fingerprints for their respective workloads.

## Reproduce

Use PowerShell 7 on Windows. Set the paths below to the original media,
a Release build of the runner at the recorded CopperScreen revision and
the two net10.0 Copper68k DLLs. Adjust the affinity masks for your host.
Use a fresh output directory for each invocation.

```powershell
$shared = @{
    RunnerDirectory = $runner
    BaselineCore = $baseline
    CandidateCore = $candidate
    Rom = $kickstart
    AboveNormal = $true
    DotnetProcessorCount = 2
}
$run = './benchmarks/amiga/run.ps1'
& $run @shared -Workload sysinfo -SysInfoScenario sysinfo-speed -SysInfoDisk $sysInfoDisk -SysInfoInput benchmarks/amiga/inputs/sysinfo-speed-target-v1.json -SysInfoWarmup 3750 -SysInfoFrames 1250 -CpuClockMultiplier 2 -AffinityMask 0xC0 -Trials 4 -Output artifacts/sysinfo-speed
& $run @shared -Workload protracker -ProTrackerDisk $proTrackerDisk -ProTrackerInput benchmarks/amiga/inputs/protracker-edit.json -ProTrackerWarmup 1000 -ProTrackerFrames 850 -CpuClockMultiplier 256 -AffinityMask 0xC00 -Trials 8 -Output artifacts/protracker-edit
```

The [runner script](../benchmarks/amiga/run.ps1) makes isolated copies of
the runner and swaps in each core. It verifies completion, supported
features, ADF mounting, the PCM path, matching fingerprints, cycles,
pixel and audio sample counts and unchanged media hashes. JIT counters
include warmup. FPS covers only the measured interval. Diagnostic captures
used zero warmup, so their FPS and output checksums are excluded.

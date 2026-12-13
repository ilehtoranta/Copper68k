# MC68040 JIT programme 2 — interpreter fallback

The [integer follow-up](JIT_INTEGER.md) investigates the 040 CoreMark
regression recorded here and repeats the shared comparisons.

On 12 December 2026 we compared the [previously qualified](JIT_WORKLOADS.md)
core `41ec6cb` with `a1e27a1`. The two changes target different causes of
fallback. Both use the existing translator, timing model and public API.

## SysInfo Speed

The SysInfo 4.4 Speed replay had both caches enabled with the MMU active.
A diagnostic build found hot PCs such as `$2632EA` rejected by the
translation path with CACR `$80008000`. The Fast RAM loop tier previously
allowed only zero or the data cache bit alone. Translated instruction fetch
in this 040 timing path bypasses the emulated instruction cache lines.

[Fast RAM loop admission](../Copper68k/M68kJitCore.FastRamLoops.cs) now
accepts this additional CACR value only during translated dispatch with
guardable identity mappings. Every bind still checks ready ATC entries,
access rights, code generations, the RAM mapping and any stack writes.
Direct instruction-cached execution remains excluded. The
[regressions](../Copper68k.Tests/M68040FastRamLoopTests.cs) cover every
instruction and cycle cutoff in a mapped loop, a lost stack translation on
entry and resume, and changed code at the device boundary.

Each [Speed replay](../benchmarks/amiga/results/fallback/speed/results.csv)
retired 100,437,786 instructions through the JIT and interpreter combined.
Median compiled instructions rose from 412,500 to 85,973,880. Fallback
fell from 99.59% to 14.40% of instructions, an 85.5% reduction in count.
All four pairs produced the same CPU, hardware and output fingerprints
and ended at cycle 710,403,936. The measured interval ran 5.86–6.93×
faster across pairs. Median reported allocation increased from 2,435,824
to 2,794,048 bytes.

## CoreMark list reversal

In the shared image the loop at `$164C` reverses a singly linked list.

```asm
    MOVEA.L D1,A2
    MOVE.L  (A2),D1
    MOVE.L  A0,(A2)
    MOVEA.L A2,A0
    TST.L   D1
    BNE.S   $164C
```

Tracing repeated exits from the compiled root revealed a pending target
at `$167E`, opcode `$2290` (`MOVE.L (A0),(A1)`). It uses the memory bus.
The compiler supported it, but the missing-target heuristic counted it
as unsupported because it needed memory access. Eight such exits disabled
the source trace. This explains why the previous results varied with
background compilation.

The [JIT](../Copper68k/M68kJitCore.cs) now applies the bus eligibility
rule for supported, pending MC68040 targets when bus batches are enabled.
Unsupported opcodes and zero-progress exits retain their existing limits.
A [deterministic regression](../Copper68k.Tests/M68040UncachedJitTests.cs)
simulates 16 exits while the target is pending, then checks the reversed
links and zero fallback on a two-node list.

In four [standard profiles](../benchmarks/portable/results/fallback/profiles.json)
per build, the previous core reported 189,312 fallbacks at `$164C` on
every run. The new core's leading entries were around `$2042` instead.
To check the whole loop beyond the profiler's top five, we ran four more
[untimed pairs](../benchmarks/portable/results/fallback/list.json) with
the same core binaries. After 16 warmups, the previous core fell back
189,312 times at **each** of the first five instructions, 946,560 in
total. The candidate recorded zero at all six PCs in every run.

The second check used a diagnostic copy of the benchmark. After the
profile pass in [PortableGuest.cs](../Copper68k.Benchmarks/PortableGuest.cs),
it read the JIT's private `_fallbackRootCauses` dictionary, grouped all
reasons by `(uint)(CauseKey >> 17)` as in `FormatFallbackRootTop`, and
reported the six even PCs from `$164C` through `$1656`. Each sum over all
PCs equaled the total fallback count. State and RAM matched the interpreter.

## Checked integer workloads

All engines emulate an MC68040. The target column names the compiler
option used for each guest. Times are median seconds, throughput ratios
are paired within trials and fallback counts are medians. These are
checked guest executions. No official scores are derived.

| Workload | Target | Pairs | Interpreter | Previous JIT | New JIT | Unicorn | vs previous | vs Unicorn | Fallback before → after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreMark | `-m68000` | 32 | 1.936 | 0.820 | 0.399 | 0.117 | 2.118× | 0.291× | 1,123,892 → 177,332 |
| Dhrystone | `-m68000` | 32 | 1.779 | 0.544 | 0.559 | 0.283 | 0.992× | 0.501× | 300,043 → 300,043 |
| Dhrystone | `-m68040` | 8 | 2.016 | 0.866 | 0.849 | 0.310 | 1.004× | 0.362× | 475,051 → 475,051 |
| CoreMark | `-m68040` | 36 | 1.943 | 0.722 | 0.759 | — | 0.960× | — | 816,813 → 816,813 |

The shared CoreMark image ran faster in all 32 pairs. Fallback dropped
84.2% from 9.664% to 1.525% of 11,630,005 instructions. Median allocations
on the executing thread fell from 13,357,000 to 3,775,700 bytes.
Fifteen candidate passes still installed translations. The four series
shared warm workers within each series and used fresh workers between
series. JIT launch order reversed for the middle two.

| Shared CoreMark | First JIT | Paired speedup | Previous fallback | New fallback |
| --- | --- | ---: | ---: | ---: |
| [1](../benchmarks/portable/results/fallback/portable-1.csv) | Previous | 2.243× | 1,123,892 | 177,332 |
| [2](../benchmarks/portable/results/fallback/portable-2.csv) | New | 2.081× | 1,123,904 | 177,332 |
| [3](../benchmarks/portable/results/fallback/portable-3.csv) | New | 2.590× | 1,123,892 | 79,988 |
| [4](../benchmarks/portable/results/fallback/portable-4.csv) | Previous | 1.874× | 1,123,892 | 177,401.5 |

The [040 Dhrystone](../benchmarks/portable/results/fallback/040-dhrystone.csv)
result passed on both guarded builds. For 040 CoreMark, Unicorn's
[wide multiply exception](JIT_WORKLOADS.md) precludes a valid timing.
The [first](../benchmarks/portable/results/fallback/040-coremark.csv)
040 CoreMark series showed a 5.3% slowdown. Three more series used the
same order reversal as the shared guest. Their paired ratios were
[0.998×](../benchmarks/portable/results/fallback/040-coremark-2.csv),
[0.932×](../benchmarks/portable/results/fallback/040-coremark-3.csv) and
[0.975×](../benchmarks/portable/results/fallback/040-coremark-4.csv).

Treat the pooled 4.0% slowdown on that image as a regression to investigate.
Median allocation increased from 11,700,696 to 11,892,996 bytes despite
identical median fallback counts. The same five PCs led the
[separate 040 profiles](../benchmarks/portable/results/fallback/profiles040.json)
for both builds. They include `TST.L A0`, two `BFEXTU` sites and a long
multiply. The profiles do not establish which work caused the slowdown.

## Short-loop controls

The [nine paired trials](../benchmarks/portable/results/fallback/loops.csv)
used 60,000,005 instructions per image. The candidate beat Unicorn 2.1.4
in all 18 comparisons. Rates are median guest MIPS. Ratios are medians
of paired throughput ratios, so they can differ from ratios of medians.

| Loop | Previous | Candidate | Unicorn | vs previous | vs Unicorn |
| --- | ---: | ---: | ---: | ---: | ---: |
| Register | 2,557.6 | 2,738.1 | 750.8 | 1.078× | 3.658× |
| RAM | 128.5 | 125.9 | 31.6 | 0.986× | 3.991× |

The RAM result dipped 1.4% on paired timings. Its rate range overlapped
the previous build's (120.4–129.3 versus 125.3–133.6 MIPS). In separate
untimed RyuJIT dumps, the native listings at `$1010` matched across builds
after normalizing process addresses, with 2,408 bytes for register and
4,436 for RAM. The Tier 0 list trace at `$164C` also matched at 14,691
bytes. Keeping that trace available accounts for the change in coverage.

The [full internal study](../benchmarks/jit/results/fallback/study.csv)
checked 13 warm and 14 cold workloads with five pairs each. The
[longer control](../benchmarks/jit/results/fallback/control.csv) repeated
eight warm workloads with 11 pairs. All 446 JIT samples matched their
interpreter's cycle count, state and memory. In the longer run the
register, conditional, read, sequential, random and mixed cases had zero
fallback and zero measured allocation. Their paired ratios were 1.022×,
1.016×, 0.997×, 1.013×, 0.974× and 0.971× respectively. The deliberate
fallback case still interpreted half the instructions and ran at 0.966×.
The self-modifying control varied between 0.955× in the first study
and 1.054× in the longer run. The two tests used different budgets.

## Amiga controls

We repeated the [application scenarios](JIT_AMIGA_WORKLOADS.md) on the
same .NET 10 CopperScreen runner and media. Both builds matched the earlier
CPU, hardware and output fingerprints and elapsed guest cycles in all 18
pairs. The runner also checked completion, pixels, audio sample counts and
the real PCM path. Counts include warmup. Host FPS covers the timed window
only. The ratio is the median of candidate FPS divided by previous FPS
within each pair.

| Replay | Pairs | Clock | Previous FPS | New FPS | Paired ratio | Median fallback before → after |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| [SysInfo Speed](../benchmarks/amiga/results/fallback/speed/results.csv) | 4 | 2× | 32.93 | 211.05 | 6.471× | 100,025,286.5 → 14,463,906 |
| [ProTracker editing](../benchmarks/amiga/results/fallback/editor/results.csv) | 8 | 256× | 194.37 | 204.69 | 0.979× | 7,651,190 → 7,651,063.5 |
| [SysInfo startup](../benchmarks/amiga/results/fallback/startup/results.csv) | 3 | 256× | 183.36 | 187.68 | 1.024× | 13,033,601 → 13,034,533 |
| [ProTracker startup](../benchmarks/amiga/results/fallback/startup/results.csv) | 3 | 256× | 162.53 | 163.00 | 1.007× | 3,778,958 → 3,778,857 |

ProTracker editing varied from 0.72× to 1.22×. The two builds still
used the interpreter for about 95% of these instructions. This scenario
exercises pattern entry and playback without a loaded sample. The 256×
SysInfo startup scenario does not exercise Speed. The 2× Speed result
measures host emulation throughput, independent of the number displayed
inside SysInfo.

## Qualification

The [approved semantic gate](COPPER68K_QUALIFICATION_SCOPE.json) passed
on the same net11.0 Release core used in the benchmarks. The
[qualification record](../benchmarks/portable/results/fallback/qualification.json)
includes the binary and policy hashes. Both net10.0 and net11.0 built
successfully.

* The deterministic suite covered 86,663,530 logical cases in 783 batches.
  The deep suite added 320,000 cases in 32 reports with seed 68020.
  Every required report passed with zero mismatches, unsupported or
  untested cases.
* The combined synthetic filter passed 855 tests with no skips. The
  complementary filter passed 6,557 tests with 108 skips, including
  opt-in and external references. No tests failed.

The synthetic scope excludes enabled-MMU operation and physical timing.
The targeted mapped-loop tests and matching Amiga replays provide
separate evidence for the changed cache and translation path. The
max-speed MC68040 timing policy remains approximate.

To repeat the [qualification procedure](JIT_WORKLOADS.md), build in
Release and run the complementary tests with two logical processors
and the synthetic suite with six. This run used an isolated test
assembly and validated the fresh reports with
`scripts/test-copper68k-synthetic.ps1 -Deep -ValidateReportsOnly`.

## Reproduction

The Ryzen 5 5600X ran Windows 11 Home with the Balanced power plan and
concurrent jobs including qualification. Small time differences on this
machine are uncertain. Compare engines within the same series. See
[host and binary hashes](../benchmarks/portable/results/fallback/run.json)
and the [portable instructions](../benchmarks/portable/README.md#repeat-the-fallback-study)
for the guest builds, worker order, counts, checks and audit command.
Use the same .NET 11 harness in both directories and set
`DOTNET_PROCESSOR_COUNT=2`. For the untimed CoreMark profiles use mask
`0x300` and alternate which build runs first over four pairs on the shared image and two on the 040 image.

For the short loops and internal controls, use the same `$base` and
`$new` variables in a dedicated PowerShell process. Adjust masks to suit
the host. For separate disassembly runs follow the
[native inspection instructions](JIT_REGISTER_LOOPS.md) with both short
images and the shared CoreMark profile command.

```powershell
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
uv run --python 3.13 --with unicorn==2.1.4 python benchmarks/comparison/jit_pair.py $base $new loops.csv --trials 9 --above-normal
(Get-Process -Id $PID).ProcessorAffinity = 0xC
./benchmarks/jit/measure.ps1 -Baseline $base -Candidate $new -Phase all -Trials 5 -Instructions 12000001 -Warmup 5000000 -AboveNormal -Output study.csv
./benchmarks/jit/measure.ps1 -Baseline $base -Candidate $new -Phase warm -Trials 11 -Instructions 60000001 -Warmup 10000000 -SlowInstructions 600003 -Workload register,conditional,read,sequential,random,mixed,fallback,self-modifying -AboveNormal -Output control.csv
```

For the Amiga runs use the [replay commands](JIT_AMIGA_WORKLOADS.md#reproduce)
with affinity `0xC0` for both applications and the two net10.0 builds in
this report. For the startup pair use the original CopperScreen
`Workloads/utilities-sysinfo-speed-v2.json` as `$startupInput`.
Runner, core and media hashes are recorded for
[Speed](../benchmarks/amiga/results/fallback/speed/metadata.json),
[editing](../benchmarks/amiga/results/fallback/editor/metadata.json)
and [startup](../benchmarks/amiga/results/fallback/startup/metadata.json).

```powershell
& $run @shared -Workload all -SysInfoDisk $sysInfoDisk -ProTrackerDisk $proTrackerDisk -SysInfoInput $startupInput -AffinityMask 0xC0 -Trials 3 -Output artifacts/startup
```

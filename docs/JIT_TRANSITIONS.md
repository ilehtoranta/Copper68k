# MC68040 JIT programme 2 — trace execution and transitions

On the shared CoreMark image, Copper68k beat Unicorn 2.1.4 in **101
of 128 pairs**. Its median paired throughput was **1.047×** Unicorn's.
The new build also led in every shared Dhrystone pair and all nine
pairs of each short loop. These results compare guest execution on
one Windows x64 host. They are neither official CoreMark scores nor DMIPS.

## Paired timings

The comparison uses the [previously qualified integer core](JIT_INTEGER.md)
`b215fc8` and `56e71f3` on 12 December 2026. All engines emulate an
MC68040. The compiler targets distinguish guest binaries. Compare
engines on the same row.

| Guest | Compiler target | Pairs | Interpreter ms | Previous JIT ms | New JIT ms | Unicorn ms | vs previous | vs Unicorn |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreMark | `-m68000` | 128 | 1,827.96 | 195.37 | 111.79 | 117.10 | 1.767× | **1.047×** |
| Dhrystone | `-m68000` | 128 | 1,984.12 | 298.62 | 166.75 | 313.71 | 1.739× | **1.903×** |
| CoreMark | `-m68040` | 72 | 1,866.87 | 163.26 | 105.06 | — | 1.563× | — |
| Dhrystone | `-m68040` | 32 | 1,698.11 | 288.34 | 188.59 | 275.06 | 1.536× | **1.456×** |

Times are medians. Ratios divide reference time by candidate time
within each pair, then take the median. Above one favors Copper68k.
The shared CoreMark series used 16 iterations per seed and 11,630,005
guest instructions per pass. The four series gave 1.029×, 1.057×,
1.061× and 1.043× versus Unicorn. The two middle series reversed the
JIT worker launch order. Splitting each process into its first and last
16 trials gave 1.039× and 1.052× overall. The lead is modest and
depends on the host. Individual passes still lost to Unicorn.

Unicorn 2.1.4 stops on a [wide multiply](JIT_WORKLOADS.md) in the
040 CoreMark image. The candidate beat the previous Copper68k build in
all 72 pairs on this image and in all 128 on the shared image.
On 040 Dhrystone it beat Unicorn in all 32 pairs.

All 1,368 portable samples passed the
[execution checks](../benchmarks/portable/README.md#execution-and-validation).
See the raw shared series
[1](../benchmarks/portable/results/transitions/portable-1.csv),
[2](../benchmarks/portable/results/transitions/portable-2.csv),
[3](../benchmarks/portable/results/transitions/portable-3.csv) and
[4](../benchmarks/portable/results/transitions/portable-4.csv).
The same directory contains [040 Dhrystone](../benchmarks/portable/results/transitions/040-dhrystone.csv)
and four [040 CoreMark series](../benchmarks/portable/results/transitions/).

Median fallback counts were unchanged between builds. Shared CoreMark
had a median of four interpreter instructions per pass and shared
Dhrystone had zero. Both had zero median executing-thread allocation.
The 040 images had 1,166 and 75,000 median fallbacks respectively.
During 24 of 128 timed shared CoreMark passes and 26 of 72 timed 040
passes the new JIT still installed traces. The measurement includes
those passes. The shared candidate ranged from 98.37 to 294.84 ms.
Process startup and the usual two to six warmups are excluded.

## Where the time went

The [managed profiles](../benchmarks/portable/results/transitions/samples.csv)
sample a resident JIT worker for eight seconds after at least 16 extra
passes and two consecutive passes without new traces. No new traces
were installed during any of the four captures. CoreMark fell back four
times per pass in both builds. Dhrystone had zero fallbacks in both.
These separate runs isolate execution costs once compilation settles.

| Exclusive managed sample share | Previous | New |
| --- | ---: | ---: |
| CoreMark bus trace dispatch | 17.29% | 14.13% |
| Dhrystone bus trace dispatch | 18.48% | 14.58% |
| CoreMark matrix loop at `$1B70` | 8.32% | 6.65% |
| CoreMark multiply helper at `$24B8` | 9.09% | 7.29% |

`CompleteV2TraceExecution` accounted for 4.39% of the previous CoreMark
samples and 4.40% on Dhrystone. Neither new capture had an exclusive
sample in that method. This measures shares of different totals and
includes inlined work in the caller. The timed comparisons measure the
overall benefit.

### Trace transitions

The previous dispatcher checked a set of known branches, looked up the
destination and evaluated promotion criteria repeatedly. On direct RAM
MC68040 buses with flush-only code invalidation, a 1,024-slot table now
remembers already validated edges. A hit requires the exact source,
destination, architectural PC and MMU generation. A collision or
generation change takes the ordinary lookup path. Replacement, disabling
a root and reset invalidate links. Both halves of the edge key retain
all address bits after normalization.

Execution counts now live on trace entries. The direct path checks
promotion eligibility at the next relevant hit count or when side exits
reach a threshold. Blocking a tier recomputes the threshold. This
avoids repeated dictionary probes on straight-line and fully promoted
traces. The dispatcher skips unavailable loop probes and flushes pending
RAM work on normal and exceptional exits. It retains instruction and
cycle limits, stopped and halted checks, and fetch fault handling.

### Trace execution

* The immutable RAM map can expose a zero-wait first bank backed at
  offset zero. Aligned transfers in the backed range use a short path.
  Subsequent banks qualify only if each maps a whole bank of the same
  RAM at offset zero. The backing offset wraps at the bank boundary
  while write publication uses the original physical address. Other
  mappings retain the banked resolver and bus paths.
  Calls and returns also require stable physical
  mapping, direct identity translation and permission for the stack
  transfer. They update the active stack pointer. Writes participate
  in dirty range publication.
* Direct graphs group eligible register operations and keep only live
  registers across calls, MOVEM and PEA. Ordinary probe statistics move
  to the paths that actually use those probes. The minimal timing
  profile emits ASR and LSR immediate operations directly, replaces
  all five arithmetic flags and avoids calculating unused variable
  multiply timings.
* Moving operand fault catches out of generated code increased a paired
  pilot median from 75.9 to 82.8 ms on CoreMark. That experiment was
  removed. The existing per-transfer exception paths remain.

Separate RyuJIT dumps showed smaller Tier 1 methods on this x64 host.
The matrix loop fell from 9,051 to 5,842 bytes, the multiply routine
from 10,719 to 6,128 and the CRC routine at `$2426` from 11,138 to
6,765. The register and RAM controls at `$1010` fell from 2,408 to
2,052 and 4,436 to 3,504 respectively. Code size alone does not predict
speed.

The [integer tests](../Copper68k.Tests/M68040UncachedJitTests.cs)
compare shifts and dependent flag consumers with the interpreter at
each instruction cutoff. The [direct RAM tests](../Copper68k.Tests/M68040AcceleratedMovemTests.cs)
cover the final in-bounds transfer, misalignment and backing-store
misses, mirrored and distinct banks, both direct and ordinary stacks, and a changed callee on reset.

## Register and RAM throughput

Each [short loop](../benchmarks/portable/results/transitions/loops.csv)
executed 60,000,005 guest instructions. The candidate beat both engines
in all nine pairs per workload. The timing columns below give median
guest MIPS. Ratios use the same paired method as the program timings.

| Loop | Previous | New | Unicorn | vs previous | vs Unicorn |
| --- | ---: | ---: | ---: | ---: | ---: |
| Register | 3,426.4 | 5,761.9 | 910.7 | 1.672× | 6.118× |
| RAM | 155.8 | 214.0 | 38.4 | 1.305× | 5.355× |

## Wider controls

The [internal workloads](../benchmarks/jit/results/transitions/study.csv)
caught a problem missed by the short RAM loop. In the
[first implementation](../benchmarks/jit/results/transitions/first-bank.csv)
only the first mapping used the short path. In the study bus the same
1 MiB of RAM is mapped repeatedly. Data at `$220000` went through the
out-of-line bank resolver on every access. The correction validates
consecutive mirrors when constructing the core and masks the array
offset. The five-trial ratios below compare each build with `b215fc8`
in its own run.

| Warm workload | First bank only | With mirrored banks |
| --- | ---: | ---: |
| Read | 0.193× | 1.171× |
| Sequential | 0.360× | 1.213× |
| Random | 0.510× | 1.103× |
| Effective address | 0.829× | 1.165× |
| Mixed | 0.475× | 1.143× |

All 270 final JIT samples across 13 warm and 14 cold controls agreed
with the interpreter on counts, cycles, CPU and RAM digests. The nine
warm throughput workloads had zero median fallback and allocation.
The first five pairs also showed lower warm call/return throughput
(0.852×) and lower cold register and promoted-loop throughput
(0.630× and 0.600×). In a [15-pair repeat](../benchmarks/jit/results/transitions/repeat.csv)
on a different core, those ratios were 1.007×, 0.996× and 0.913×.
All 120 additional JIT samples passed the same checks. Cold promoted
loops deserve further investigation. The other small differences were
sensitive to the run.

The .NET 10 [SysInfo Speed](../benchmarks/amiga/results/transitions/speed/results.csv)
and [ProTracker editing](../benchmarks/amiga/results/transitions/editor/results.csv)
replays matched the previous CPU, hardware, output and cycle
fingerprints in all three and four pairs respectively. The paired FPS
ratios were 0.996× and 1.021×. These samples do not establish an
application speedup.

## Qualification and remaining work

The [approved semantic gate](COPPER68K_QUALIFICATION_SCOPE.json) passed
on the same .NET 11 Release core as the final timings. The
[qualification record](../benchmarks/portable/results/transitions/qualification.json)
includes the core, test and policy hashes. The .NET 10 and 11 builds
both passed.

* The deterministic suite covered 86,663,530 cases in 783 batches.
  The deep suite checked another 320,000 cases across eight models and
  four groups with seed 68020. All 32 seeded reports passed.
* The synthetic filter passed 855 tests with no skips. The complementary
  filter passed 6,598 with 108 skips, including optional external
  references. There were no failures.

We repeated the [qualification procedure](JIT_FALLBACK.md#qualification)
with six logical processors for synthetic tests and two for the other
tests. Only the final build's completed run is counted. Qualification
of the intermediate first-bank build was stopped after the mirror fix.
Physical timing and enabled-MMU coverage remain outside this gate.

The next investigation should separate time waiting for the compiler
from time generating code for large graphs, especially in the cold
promoted loop. Also measure other RAM layouts before extending the
mirror optimization. The 040 Dhrystone fallback count still warrants
checking full-format addressing and signed division independently.

## Reproduce

See the [host, binary hashes and profile counts](../benchmarks/portable/results/transitions/run.json)
and [portable commands](../benchmarks/portable/README.md#repeat-the-trace-transition-study).
The .NET 11 Release harness was identical for both builds. A Ryzen 5
5600X ran these comparisons under concurrent load, including synthetic
qualification. Timings can vary with contention. Use the paired ratios
within a series for comparisons.

For the internal controls, run the following in a dedicated PowerShell
process with the same DLL paths. Use `945c536` as the candidate to
reproduce the intermediate first-bank comparison. The final candidate
is `56e71f3`. The `source_head` field records the checkout at measurement
start. The final DLL was built from the changes committed as `56e71f3`
while that measurement was underway. Check `core_revisions` and the DLL
hashes for the actual pair.

```powershell
$env:DOTNET_PROCESSOR_COUNT = '2'
(Get-Process -Id $PID).ProcessorAffinity = 0xC00
./benchmarks/jit/measure.ps1 -Baseline $base -Candidate $new -Phase all -Trials 5 -Instructions 12000001 -Warmup 5000000 -AboveNormal -Output "$out/study.csv"
(Get-Process -Id $PID).ProcessorAffinity = 0x300
./benchmarks/jit/measure.ps1 -Baseline $base -Candidate $new -Phase all -Trials 15 -Workload register,promoted-loop,call-return,fallback -Instructions 12000001 -Warmup 5000000 -AboveNormal -Output "$out/repeat.csv"
```

For disassembly, use the [short images](JIT_REGISTER_LOOPS.md) and
the portable CoreMark `profile` command with `DOTNET_JitDisasm=M68kV2*`
and a separate `DOTNET_JitStdOutFile` for each process. Read the Tier 1
method for each root. The [Amiga reproduction steps](JIT_AMIGA_WORKLOADS.md#reproduce)
use the .NET 10 builds with affinity `0xC0` for both runs and trial
counts three and four.

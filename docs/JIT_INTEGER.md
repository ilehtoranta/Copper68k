# MC68040 JIT programme 2 — integer programs

The [follow-up study](JIT_TRANSITIONS.md) uses this build as its baseline
and compares warmed trace dispatch and execution against Unicorn.

This study compares `a1e27a1`, the [previously qualified core](JIT_FALLBACK.md),
with `b215fc8` on 12 December 2026. All engines emulate an MC68040.
The compiler targets label different guest binaries. Compare engines
within a row. The timings cover complete guest executions and do not
establish official CoreMark scores or DMIPS.

## Checked timings

The MC68040 CoreMark regression is recovered. The new build beat the
previous core in all 72 pairs on that image. On shared Dhrystone it
finished ahead of Unicorn 2.1.4 in 46 of 64 trials. Shared CoreMark
still trails Unicorn, winning 11 of 64.

| Guest | Compiler target | Pairs | Interpreter s | Previous JIT s | New JIT s | Unicorn s | vs previous | vs Unicorn |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreMark | `-m68040` | 72 | 2.020 | 0.848 | 0.182 | — | **4.560×** | — |
| CoreMark | `-m68000` | 64 | 1.943 | 0.456 | 0.210 | 0.131 | **1.957×** | 0.600× |
| Dhrystone | `-m68000` | 64 | 2.111 | 0.749 | 0.323 | 0.333 | **2.287×** | 1.047× |
| Dhrystone | `-m68040` | 16 | 1.843 | 0.774 | 0.340 | 0.297 | **2.259×** | 0.866× |

Times are medians. For ratios, divide the reference time by the new
time **within each pair** and take the median. Above 1 favors the new build. The host
was a Ryzen 5 5600X under concurrent load. Small differences such as
the Dhrystone lead can change with scheduling. Unicorn cannot finish
the 040 CoreMark image due to the [wide multiply](JIT_WORKLOADS.md).
The shared image uses the same guest bytes on every engine.

| Guest and target | Median fallback before → after | Median allocated bytes before → after | New time range (s) | First half vs previous | Second half vs previous |
| --- | ---: | ---: | ---: | ---: | ---: |
| CoreMark 040 | 816,708 → 1,164 | 9,327,344 → 1,896 | 0.153–0.863 | 4.560× | 4.560× |
| CoreMark shared | 177,332 → 19 | 3,764,904 → 336 | 0.187–0.918 | 1.899× | 2.008× |
| Dhrystone shared | 300,043 → 33 | 365,784 → 112 | 0.279–0.653 | 2.328× | 2.273× |
| Dhrystone 040 | 475,051 → 75,017 | 584,968 → 90,584 | 0.319–0.686 | 2.268× | 2.259× |

Allocations count the executing thread only. Background compilation
continued into 31 of 64 shared CoreMark passes and 37 of 72 on 040.
The worst pass on each image had 721,553 and 482,913 fallbacks
respectively. The first and second halves are fixed within each process,
including all outliers. Warmup remains a limitation. The harness excludes
startup and two to six warmup passes from the timed windows.

The four shared series used fresh processes and reversed the order of
the JIT workers in the middle two. The paired Dhrystone advantage over
Unicorn ranged from 0.999× to 1.077× across series. Shared CoreMark
ranged from 0.555× to 0.637×. Near-zero median fallback leaves the
cost of compiled execution and transitions between traces as the next
targets. Measure those separately from cold translation.

All 900 timed integer samples including the historical controls passed
the [result checks](../benchmarks/portable/README.md#execution-and-validation).
The raw shared series are [1](../benchmarks/portable/results/integer/portable-1.csv),
[2](../benchmarks/portable/results/integer/portable-2.csv),
[3](../benchmarks/portable/results/integer/portable-3.csv) and
[4](../benchmarks/portable/results/integer/portable-4.csv).
The 040 series include [Dhrystone](../benchmarks/portable/results/integer/040-dhrystone.csv)
and CoreMark [1](../benchmarks/portable/results/integer/040-coremark-1.csv),
[2](../benchmarks/portable/results/integer/040-coremark-2.csv),
[3](../benchmarks/portable/results/integer/040-coremark-3.csv) and
[4](../benchmarks/portable/results/integer/040-coremark-4.csv).

## Investigating the 040 CoreMark slowdown

The prior study found 4.0% lower paired throughput from `41ec6cb` to
`a1e27a1` for the `-m68040` image. We reran those exact core binaries
with the same benchmark DLL in [normal](../benchmarks/portable/results/integer/control-1.csv)
and [reversed](../benchmarks/portable/results/integer/control-2.csv)
worker order. Each series had 18 trials. The change reproduced at
**−2.8%** overall (0.975× and 0.972× by series).

Both builds again had 816,813 median fallbacks. Median executing-thread
allocation went from 12,516,112 to 12,394,524 bytes, reversing the small
increase previously observed. In an [untimed profile](../benchmarks/portable/results/integer/profiles.json)
per build, both had 15,278 exits to missing targets within a trace,
no disabled roots at the end and almost identical trace hit counts
(1,182,050 and 1,182,062). The number of failed worker compilations
varied (55 and 85). These samples do not establish the cause of the
small timing difference. They do show that the shared image's disabled
list loop was a poor explanation for the 040 result.

## What changed

1. **Large generated methods.** A diagnostic build recorded the worker's
   caught exceptions. Explicit `ldloca.s` failed when an IL local index
   exceeded 255. This affected all 15 repeatedly failing Dhrystone roots
   in an intermediate build, including the record copy starting at
   `$1040`. It also affected CoreMark roots such as `$2042` and `$1F54`.
   The worker retried these graphs after each blacklist interval.
   The [emitter](../Copper68k/M68kJitCore.cs) now lets ILGenerator encode
   the local address. A 48-longword copy reproduced the exception with
   the previous emitter and now checks every copied word and both pointers.
2. **Register forms.** The 040 matrix loop had two consecutive static
   `BFEXTU` instructions at `$1AE0` and `$1AE4`, followed by `MULS.L` at
   `$1AE8`. The [decoder](../Copper68k/M68kDecodedInstruction.cs) and V2
   emitter now support immediate offset/width register extracts, signed
   and unsigned register multiplies with a 32-bit result, `TST.W/L An`,
   `EXTB.L Dn` and `Scc Dn`. The field wraps around the register and the
   first field bit sets N. Multiplication checks whether the low 32 bits
   widen back to the full product to determine V. The MC68000 and
   non-V2 paths retain their existing instruction sets. Dynamic bit fields,
   wide products, reserved extensions and full-format indexing stay out
   of this compilation path.
3. **Dispatch.** A failed dequeue used to clear a large result structure
   on each poll. The JIT now checks for an empty completion queue first.
   Direct RAM MC68040 batches also reuse the existing validated handoff
   after `JSR`, `BSR` and `RTS`. Stack transfers still follow the normal
   call and return paths. The chain checks PC, trace validity, cycle
   and instruction budgets before continuing. In two exploratory shared
   Dhrystone runs, chaining gave 1.49× and 1.50× the throughput of the
   build with the register, emitter and polling changes alone.

The [integer and copy tests](../Copper68k.Tests/M68040UncachedJitTests.cs)
exercise partial execution, overflow, source/destination aliasing, wrapped
fields, all 16 conditions and excluded encodings. The
[direct RAM tests](../Copper68k.Tests/M68040AcceleratedMovemTests.cs)
check call and return cutoffs against the interpreter, including the stack.
Both call tests failed the handoff assertion before the dispatch change.

## Register and RAM controls

Both controls beat Unicorn in all [nine pairs each](../benchmarks/portable/results/integer/loops.csv).
Throughput is median guest MIPS over 60,000,005 instructions.

| Loop | Previous | New | Unicorn | vs previous | vs Unicorn |
| --- | ---: | ---: | ---: | ---: | ---: |
| Register | 2,830.9 | 2,891.3 | 851.1 | 1.009× | 3.397× |
| RAM | 143.3 | 144.3 | 35.6 | 0.999× | 4.016× |

Separate untimed RyuJIT dumps of the hot trace at `$1010` matched after
normalizing process addresses. The register trace remained 2,408 bytes
and RAM 4,436 bytes. Across the [internal study](../benchmarks/jit/results/integer/study.csv),
all 270 JIT samples matched the corresponding interpreter's cycles, state
and RAM over 13 warm and 14 cold workloads. The nine warm throughput
controls had zero fallback and measured allocations. Warm paired ratios
included 1.193× for call/return, 0.961× for mixed and 0.982× for effective
addresses. The short-loop advantages do not generalize to every workload.

## Diagnostics and limits

The [before and after profiles](../benchmarks/portable/results/integer/profiles.json)
show 962 failed worker compilations becoming zero in a separate shared
Dhrystone pass. Completed handoffs rose from 75,000 to 775,010.
The 040 Dhrystone pass still failed 253 worker requests and fell back
at `$1236`, `$155E` and `$157E`. Test signed long division and full-format
addressing independently before extending coverage there.

The 040 CoreMark profile went from 816,751 fallbacks to 14,973 and
85 failed compilations to zero. Shared CoreMark had **717,390** fallbacks
in one diagnostic pass even after 16 warmups. Of these, 672,462 were
classified as warming and 44,928 as missing traces. No root was disabled
at the end. This is a separate observation from the timed series.
Successful large methods can still be expensive to compile.

[Managed thread samples](../benchmarks/portable/results/integer/samples.csv)
include startup and warmup. Before the changes, stacks containing the
fallback method accounted for 35% of the shared Dhrystone samples, 43%
of shared CoreMark and 42% of 040 CoreMark. In the new captures these
shares were 3%, 54% and 66%. The captures ran under differing contention
and include active translation. They indicate where to examine warmup
costs. Use the paired series to assess throughput. Profile queue latency,
compilation time and code size by root before raising trace budgets.

## Amiga controls

The .NET 10 [SysInfo Speed](../benchmarks/amiga/results/integer/speed/results.csv)
and [ProTracker editing](../benchmarks/amiga/results/integer/editor/results.csv)
replays matched the previous CPU, hardware, output and cycle fingerprints
in all three and four pairs respectively. Paired FPS ratios were 1.041×
and 1.039×. Fallback changed by less than 0.1% on both workloads.
These small samples give no basis for a general application speed claim.
The [Speed](../benchmarks/amiga/results/integer/speed/metadata.json) and
[editing](../benchmarks/amiga/results/integer/editor/metadata.json)
metadata identify the unchanged CopperScreen runner and inputs.

## Qualification

The [approved semantic gate](COPPER68K_QUALIFICATION_SCOPE.json) passed
for the same .NET 11 Release core used in the timed integer runs.
The [qualification record](../benchmarks/portable/results/integer/qualification.json)
contains the test, engine and policy hashes. Both .NET 10 and .NET 11 built.

* All 783 deterministic batches passed with 86,663,530 logical cases.
  The deep suite added 320,000 passing cases across 32 reports on
  eight models. The validator found no mismatches, unsupported or
  untested cases in the required reports.
* The synthetic and deep filters passed 855 tests with no skips.
  The complementary filter passed 6,585 tests with 108 skips including
  opt-in and external references. No tests failed.

The [previous qualification procedure](JIT_FALLBACK.md#qualification)
was repeated with seed 68020, six logical processors for synthetic tests
and two for the other tests. After the timed comparisons finished, the
synthetic test process ran at Above Normal priority. The coverage gate
does not certify hardware timing. The 040 max-speed model remains
approximate.

## Reproduce

Use the [portable guest build and measurement steps](../benchmarks/portable/README.md#repeat-the-integer-study).
The [run metadata](../benchmarks/portable/results/integer/run.json)
records core and harness identities. For short loops and internal tests
repeat the first two comparisons in the [previous study](JIT_FALLBACK.md#reproduction),
using the current pair of builds. The internal study used
[these parameters](../benchmarks/jit/results/integer/study.csv.json).
Use the same [Amiga inputs and commands](JIT_AMIGA_WORKLOADS.md#reproduce)
with affinity `0xC0` for both runs and trial counts 3 and 4.

For diagnostics, repeat the four `profile` commands in the portable
instructions for each build. The separate diagnostic harness read
`jit.Counters`, the size of `_v2DisabledRootReasons` and the per-PC
counts [as before](JIT_FALLBACK.md#coremark-list-reversal) after each
untimed pass. Worker counters can include requests started before the
pass. Compare each end-state and RAM digest with the interpreter.
To inspect failed IL emission, break on thrown `InvalidOperationException`
inside `M68kJitCompileRequest.Compile` before the worker converts it to a
failed request.

For the sampled profiles, run each profile command under
`dotnet-trace collect --profile dotnet-sampled-thread-time --format Speedscope --output <capture>.nettrace --`
with dotnet-trace 9.0.661903. Pass the resulting Speedscope JSON files
to [summarize_profile.py](../benchmarks/jit/summarize_profile.py).
The script reports the 15 leading functions by exclusive sample share.
Use `managed_functions` in the same file for inclusive shares outside
the top 15.

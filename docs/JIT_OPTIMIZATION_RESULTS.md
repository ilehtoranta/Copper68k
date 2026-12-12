# MC68040 JIT optimization results

The second programme compares [short register loops](JIT_REGISTER_LOOPS.md)
and [CoreMark and Dhrystone](JIT_TRANSITIONS.md) with Unicorn. The first
programme follows.

The managed V2 compiler now resolves direct RAM through its validated map,
specializes common integer branch conditions, batches eligible MOVEM.L
transfers and avoids requesting translations for interpreter-only system
opcodes. The [baseline protocol](JIT_PERFORMANCE_BASELINE.md) describes the
machine, execution settings and interpreter comparison for each sample.

## Paired throughput

The controlled run measured a **1.37×** geometric-mean speedup across
the 11 warm integer workloads and **1.30×** across all 13 warm workloads,
including steady fallback and repeated code modification. MOVEM and the
separate complete-lap run exceeded 2×. The aggregate came short of 1.5×. The
speedup column takes the median of seven baseline/candidate time ratios,
so it can differ from the ratio of the two independently reported medians.

| Warm workload | Baseline guest MIPS | Candidate guest MIPS | Paired speedup |
| --- | ---: | ---: | ---: |
| Register | 752.27 | 741.32 | 0.97× |
| Conditional | 187.94 | 354.75 | 1.85× |
| Conditional uncached | 264.28 | 405.90 | 1.56× |
| Promoted loop | 3,309.93 | 3,961.99 | 1.16× |
| Read | 214.79 | 256.08 | 1.21× |
| Sequential RAM | 116.08 | 162.68 | 1.39× |
| Random indexed RAM | 127.41 | 192.78 | 1.51× |
| Effective address | 270.88 | 311.47 | 1.15× |
| Mixed | 141.53 | 176.38 | 1.25× |
| MOVEM | 7.00 | 19.09 | 2.74× |
| Call and return | 9.88 | 9.73 | 0.98× |
| Fallback | 3.63 | 3.60 | 1.00× |
| Self-modifying | 1.80 | 1.71 | 0.95× |

All 378 paired JIT samples matched the interpreter's final integer state,
RAM digest and guest cycle count. The 11 warm integer workloads had zero
measured allocation on both builds. The steady fallback workload fell
from median allocations of 843 KB on the emulation thread and 157 KB on
the compiler thread to zero, with essentially flat throughput.
Self-modifying code showed the widest allocation and throughput variation
among the slow workloads. Its median paired throughput fell 5.3%. Median
emulation-thread allocation fell from 339 KB to 264 KB, and compiler-worker
allocation fell from 8.41 MB to 6.56 MB. The self-modifying workload also
accounted for all measured warm GC pauses, ranging from 14 to 20 ms on
trials with collections. Concurrent recompilation affects both timing and
installed trace counts in this workload.
[Paired results, cycle rates, ns per instruction and GC telemetry](../benchmarks/jit/results/paired.csv).

The cold 256-instruction root walk executed entirely through fallback and
took a median 24.93 ms at baseline and 25.59 ms on the candidate, including
first-use managed costs. The 20,003-instruction RAM-read run installed a
median of one trace in each build and took 3.89 ms and 3.74 ms, with 3 ms
of reported compiler time in each build. Cold MOVEM took 27.79 ms and 14.35 ms
with a median of three installed traces and 4 ms of reported compiler time
in both builds. Async compilation overlaps guest execution. Cold conditional
wall time varied with the preceding workload and the number of traces
installed before the budget expired. The full run measured 11.68 ms versus
22.14 ms. In an 11-trial follow-up with conditional execution first in each
process, the median wall times were 109.03 ms and 110.90 ms. This comparison
includes managed first-use costs and provides limited evidence about
standalone translation latency.
[Cold samples](../benchmarks/jit/results/paired.csv).
[Cold conditional follow-up](../benchmarks/jit/results/cold-conditional.csv).

Four paired interpreter controls covered the register, conditional, mixed
and MOVEM images. Their geometric-mean median paired speed was 0.994×
baseline. Individual paired medians ranged from 0.985× to 1.005×.
[Interpreter control trials](../benchmarks/jit/results/interpreter.csv).

## Profile and native output

EventPipe sampled managed stacks with dotnet-trace 9.0.661903. The
[managed profile summary](../benchmarks/jit/results/managed-profile.csv)
uses the benchmark thread's managed samples, including warmup and execution.
Inlined work is charged to its containing method. The summaries are useful
for ranking work within each workload. Times and percentages from different
processes include different warmup and host scheduling costs.

| Baseline workload | Sampled bottleneck | Result |
| --- | --- | --- |
| RAM read | 86.8% exclusive in generated code. The native loop repeatedly validated the immutable bank shift, arrays and their lengths. | Constructor validation supplies the default-versus-valid discriminator. Each access still checks bank and backing storage bounds. The Tier 1 trace shrank from 1,885 to 1,794 bytes and its main stack reservation fell from 200 to 184 bytes. |
| Conditional | 86.5% exclusive in generated code and 5.5% in the generic pending-condition helper. It reconstructed all four NZVC flags for BNE and spilled several live values around the call. | EQ/NE inspect Z from masked pending results or materialized SR. DBT/DBRA use their static predicate. The sampled Tier 1 trace dropped the generic helper call and shrank from 1,038 to 1,009 bytes. Its stack reservation fell from 136 to 120 bytes. |
| MOVEM | The generated trace spent 68.4% of benchmark-thread managed time in or below the MOVEM helper, which iterated scalar bus callbacks. | Aligned MOVEM.L reads may bind a contiguous zero-wait range. An indirect store requires a CPU-private write range and completes the full span through the existing notification interface. Each physical longword must pass mapping validation before any transfer. |
| Fallback | The whole-process report included lock and spin samples during async trace requests for MOVEC. In an isolated paired experiment the prior build allocated a median 32,336 bytes on the emulation thread and 6,016 compiler-worker bytes per 1.5 million guest instructions. | The decoder's classification rejects interpreter-only system opcodes before hot-root and branch-pressure compilation requests. The workload retired the same 750,002 fallback instructions with zero measured allocation on either thread in all seven candidate trials. |
| Uncached BSR/RTS | Dispatch, batch admission, completion polling and chain execution together accounted for 65.4% of baseline benchmark-thread managed samples. | The measured loop still crosses the bus-batch boundary frequently. Short-call dispatch remains a priority for consumer traces. |

The branch code keeps the existing deferred state and independent X update.
The reduced predicate leaves NZVC available for SR materialization, other
branches and cutoffs. The MOVEM path retains scalar execution for watchable,
timed, unaligned, MMU-translated and physically rejected ranges, and while
earlier direct-RAM effects are pending. It preserves postincrement load
writeback and leaves predecrement stores on the existing transfer path.

A separate complete-lap run let pending compiles finish during warmup,
then retired 72,000,060 instructions through the existing bound loop in
each sample. The median paired speedup was **2.49×** across three trials,
with zero measured allocation and zero additional trace installs in both
builds. The promoted delegate uses the same specialized BNE predicate.
Its stack reservation fell from 232 to 216 bytes and its code grew from
2,365 to 2,724 bytes when RyuJIT inlined the condition path.
[Complete-lap trials](../benchmarks/jit/results/settled-laps.csv).

The direct-map-only experiment improved the read, sequential and
effective-address medians. Its random-access median was 6% lower with
wide overlap between trial ranges. An interim paired run before the system
filter measured a fallback slowdown and intermittent background compiler
allocation. Profiling led to the system-opcode change. The isolated follow-up
measured a 1.15× median paired fallback speedup at unchanged fallback
frequency. [Direct-map trials](../benchmarks/jit/results/direct-map.csv).
[System-filter trials](../benchmarks/jit/results/system-filter.csv).

The normal-priority final pass showed slower mixed and register runs during
host contention. A 72-million-instruction follow-up used Above Normal
priority and compared four builds in alternating order. Direct-map changes
alone left mixed at 0.86× baseline. Adding the condition specialization
raised it to 1.09× and the complete candidate measured 1.13×. The
register-only control measured 1.01×. Mixed native code kept its original
paths and shrank from 4,134 to 3,963 bytes, including removal of the generic
condition call. [Control trials](../benchmarks/jit/results/priority-control.csv).
[Control metadata](../benchmarks/jit/results/priority-control.csv.json).
[Normal-priority trials](../benchmarks/jit/results/contended.csv).

## External comparison scope

The comparison driver executes the existing 60,000,005-instruction
register and RAM images, with final PC, D0, D1 and RAM checks, on Musashi,
Unicorn and the Copper68k engines. It also supports the system QEMU TCG
MC68040. That path measures from GDB continuation to breakpoint delivery
through a loopback connection and is reported separately from library-call
times. [External comparison protocol](../benchmarks/comparison/README.md).

All 70 external samples matched the four expected end-state values. The
median library-call rates on this host were:

| Library backend | Register guest MIPS | RAM guest MIPS |
| --- | ---: | ---: |
| Copper68k MC68040 interpreter | 10.14 | 6.31 |
| Copper68k MC68040 JIT | 149.80 | 65.95 |
| Musashi MC68040 | 64.94 | 38.96 |
| Unicorn MC68040 | 446.12 | 16.84 |

System QEMU 11.1.0 measured 13.99 guest MIPS for the register image and
10.84 guest MIPS for the RAM image over its debugger-delimited interval.
The host was also running qualification tests. These measurements cover
the two flat-memory images under the stated controls.
[External trials](../benchmarks/jit/results/external.csv).
[Build and runner metadata](../benchmarks/jit/results/external.csv.json).
[QEMU Windows distribution](https://qemu.weilnetz.de/w64/2026/).

The earlier CopperScreen SysInfo 4.4 Dhrystone replay is the UAE-derived
comparison. Its 256× PAL-paced configuration scored 2,102,037 against the
supplied 4,146,390 WinUAE maximum-speed score. A separately recorded 512×
configuration scored about 4.20 million. Those scores incorporate their
respective system configuration and pacing. [SysInfo replay record](https://github.com/ilehtoranta/CopperScreen/blob/main/docs/engine/SYSINFO_040_JIT_2026-11-21.md).

Emu68 targets Arm hosts. This campaign used Windows x64, with no corresponding
Arm run. A portable Dhrystone image would provide a common integer workload
independent of the SysInfo wrapper. CoreMark adds pointer-heavy list, matrix
and state-machine code and should first pass the upstream CRC checks for
both standard seed sets. The Windows Zig 0.14.1 compiler used for the native
Musashi adapter rejected a freestanding m68k object probe. A freestanding
m68k cross-toolchain and a shared completion/timing ABI are needed to record
new portable scores. [Emu68](https://github.com/michalsc/Emu68).
[CoreMark run rules](https://github.com/eembc/coremark#run-rules).

## Correctness checks

The 14 new regression cases passed in Release. They exercise direct-RAM
bank and backing bounds, Z from pending byte results and materialized SR,
private versus scalar MOVEM writes, partial writes when a physical
longword faults, and recompilation after an interpreter-only opcode is
replaced. The .NET 10 smoke run matched the interpreter across all 14
workloads. The Release package built for .NET 10 and .NET 11, and local
package-content and API validation against 1.5.33 passed.

The final focused JIT and interrupt run passed 259 tests. GitHub CI ran
the full Release suite against the submitted CPU and test sources, with
7,390 passes, zero failures and 109 skips. The accepted synthetic validator
verified 86,663,530 logical cases. CI also passed package-content and API
validation. Later commits update the benchmark driver, data and documentation.
[Hosted verification run](https://github.com/ilehtoranta/Copper68k/actions/runs/48825237751).

## Remaining work

Use consumer-scale traces to determine whether short-call dispatch, guarded
loop admission or frequent bus exits are the next highest-value target.
Inspect native spill traffic around the RAM and condition paths across x64
and AArch64 before extending register liveness across more helper edges.
The sampled MOVEM helper and register synchronization remain material even
after the range optimization. Cold translation and frequent code changes
continue to require owner-thread work and can trigger background recompiles.
A fixed-budget cold latency trace with per-event timing would resolve the
sub-millisecond compiles that the current counters round down.

The study retains the managed compiler and existing Fast RAM loop machinery.
The measured native-code changes improve relevant workloads within RyuJIT.
A direct native backend decision needs broader host and workload evidence,
including the cost of guarding memory and publishing architectural state.

# MC68040 JIT optimization results

The managed V2 compiler now resolves direct RAM through its validated map,
specializes common integer branch conditions, batches eligible MOVEM.L
transfers and avoids requesting translations for interpreter-only system
opcodes. The [baseline protocol](JIT_PERFORMANCE_BASELINE.md) describes the
machine, execution settings and interpreter comparison for each sample.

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
| Uncached BSR/RTS | Dispatch, batch admission, completion polling and chain execution together accounted for most benchmark-thread samples. | The measured loop still crosses the bus-batch boundary frequently. Short-call dispatch remains a priority for consumer traces. |

The branch code keeps the existing deferred state and independent X update.
The reduced predicate leaves NZVC available for SR materialization, other
branches and cutoffs. The MOVEM path retains scalar execution for watchable,
timed, unaligned, MMU-translated and physically rejected ranges, and while
earlier direct-RAM effects are pending. It preserves postincrement load
writeback and leaves predecrement stores on the existing transfer path.

The direct-map-only experiment improved the read, sequential and
effective-address medians. Its random-access median was 6% lower with
wide overlap between trial ranges. An interim paired run before the system
filter measured a fallback slowdown and intermittent background compiler
allocation. Profiling led to the system-opcode change. The isolated follow-up
measured a 1.15× median paired fallback speedup at unchanged fallback
frequency. [Direct-map trials](../benchmarks/jit/results/direct-map.csv).
[System-filter trials](../benchmarks/jit/results/system-filter.csv).

## External comparison scope

The comparison driver executes the existing 60,000,005-instruction
register and RAM images, with final PC, D0, D1 and RAM checks, on Musashi,
Unicorn and the Copper68k engines. It also supports the system QEMU TCG
MC68040. That path measures from GDB continuation to breakpoint delivery
through a loopback connection and is reported separately from library-call
times. [External comparison protocol](../benchmarks/comparison/README.md).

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

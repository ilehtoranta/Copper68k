# Doom after round 3 — where the first playback loses time

17 December 2026 · PureDOOM on emulated MC68040 · Windows x64, Ryzen 5 5600X

**The first thing to change is which traces get compiled first.** A single worker was busy turning dynamic methods into native code for almost the entire first DEMO3 playback. During its first second, about 624 ms went to traces that ran at most ten times by the end of playback. The emulation thread meanwhile spent roughly half its early sampled time in fallback. The largest opportunity is to get useful native code executing sooner.

## How large is the difference?

In a [fresh comparison](doom-round3-profile.json), both engines passed the contention checks. The first playback took **8.42 s longer with Copper68k**. By playback three the difference had reversed to 0.19 s in Copper68k’s favor. One process per engine cannot establish a warm lead.

| Fresh DEMO3 | Copper68k JIT | QEMU TCG | JIT minus QEMU | JIT fallback instructions |
| --- | ---: | ---: | ---: | ---: |
| First playback | 20.261 s | 11.840 s | +8.421 s | 4,913,742 |
| Second | 12.447 s | 12.020 s | +0.427 s | 968,098 |
| Third | 12.512 s | 12.706 s | −0.194 s | 863,675 |

On the separate 35-tick DEMO1 benchmark, the fresh run took **2.194 s versus 0.142 s** on first playback and 0.255 s versus 0.141 s warm. Four standard processes passed (22 playbacks). Two more were excluded in full. One QEMU DEMO3 process reached 47.05% peak host CPU and one Copper68k DEMO1 process reached 63.77% peak load on an SMT sibling.

The [earlier comparison](doom-jit-round3.md) and its [individual passes](doom-jit-round3.csv) give a wider sample for the same JIT revision. The following table keeps those results separate from the fresh runs.

| Workload | Copper68k JIT | QEMU TCG | JIT minus QEMU |
| --- | ---: | ---: | ---: |
| DEMO3 first playback | 18.067 s | 11.574 s | 6.494 s |
| DEMO3 second | 11.975 s | 11.441 s | 0.533 s |
| DEMO3 third | 11.651 s | 11.529 s | 0.123 s |
| DEMO1 first 35 ticks | 2.220 s | 0.142 s | 2.078 s |
| DEMO1 warm 35 ticks | 0.253 s | 0.140 s | 0.112 s |

Differences use unrounded times. DEMO3 medians cover three independent processes per engine. **98.1% of the initial gap disappears by the third playback.** Third-playback ranges overlap (11.560–12.519 s and 11.516–11.803 s). A consistent warm winner is unclear. DEMO1 has one process per engine and uses the median of zero-based passes 3–7 for warm timing. It gives the compiler much less time to catch up.

### When the delay begins

I measured the same points inside DEMO3 on both engines. DEMO3 includes level loading. Its first 35 ticks are a different workload from the separate DEMO1 benchmark. These are cumulative diagnostic times from one process per engine, both passing the contention checks (`splitChecks` in the data).

| DEMO3 checkpoint | JIT first | QEMU first | JIT third | QEMU third | JIT fallback instructions, first → third |
| --- | ---: | ---: | ---: | ---: | ---: |
| Tick 1 | 1.359 s | 0.048 s | 0.059 s | 0.033 s | 968,326 → 7,051 |
| Tick 35 | 3.073 s | 0.128 s | 0.170 s | 0.110 s | 1,580,276 → 14,231 |
| Tick 2,134 and final output | 17.695 s | 11.863 s | 12.259 s | 11.703 s | 6,178,746 → 857,538 |

**By tick 35, 50.5% of the cold gap in this pair had opened after just 1.51% of the guest instructions.** As an independent check, the first 104,857,600 instructions (4.72% of DEMO3) accounted for **47–69% of the JIT’s own first-to-third elapsed difference** across four sampled processes. A separate, busier diagnostic pair (`demo3Splits`) reached tick 35 in 4.076 s versus 0.150 s. The absolute gap varies across processes. Use only matching runs to calculate the share that develops by tick 35.

## Cold compilation

### 1. Native code generation limits throughput

I timed each successful request from worker start to completion in two independent instrumented DEMO3 processes. With two physical cores and `DOTNET_PROCESSOR_COUNT=2`, the JIT uses one background compiler. All times in this table describe that worker or its queue.

| First playback | Audit A | Audit B |
| --- | ---: | ---: |
| Requests queued during playback | 3,417 | 3,420 |
| Peak queue depth on enqueue | 1,005 | 978 |
| Successful compilations wholly within playback | 2,995 | 2,918 |
| Planning | 95 ms | 116 ms |
| Building methods and emitting IL | 417 ms | 543 ms |
| Preparing delegates | 19.613 s | 22.640 s |
| Total successful compilation time | 20.128 s | 23.303 s |
| Queue wait, median / 90th percentile | 1.263 / 9.811 s | 0.997 / 10.787 s |
| Compilation, median / 90th percentile | 4.41 / 16.37 ms | 5.23 / 18.66 ms |
| Completion to install, median / 90th percentile | 14 / 38 µs | 17 / 41 µs |

`PrepareTraceEntry` calls `RuntimeHelpers.PrepareDelegate`. This stage took **97.2–97.4%** of successful compilation time. Per-worker `JitInfo.GetCompilationTime(true)` independently recorded 19.600 and 22.621 s of native compilation. Optimizing the planner or installing finished requests more frequently has little leverage here. Moving native compilation to the first delegate invocation would risk stalling emulation.

The worker and emulation thread run concurrently. Worker seconds, queue waits and emulation time cannot be added together. The main thread can interpret instructions while it waits for coverage. A queue wait of several seconds can also be harmless if the guest never needs the trace again.

### 2. A small fraction of traces earns most of the hits

Of the successful requests above, 2,912 and 2,833 were installed during the same playback.

| Use after installation through end of first playback | Audit A | Audit B |
| --- | ---: | ---: |
| Zero hits | 644 | 611 |
| Zero to ten hits, including zero | 946 (32.5%) | 905 (31.9%) |
| Worker time for those zero-to-ten-hit traces | 4.92 s | 5.59 s |
| More than 1,000 hits | 812 | 831 |
| Share of cohort hits from that last group | 99.5% | 99.5% |
| Still zero hits through the third playback | 333 | 332 |

In the first second, 112 of 164 and 87 of 131 completed requests produced installed traces with at most ten first-playback hits. **89 and 70 of those requests came from handoffs** between traces. Common guest routines included `ST_loadGraphics`, `P_LoadLineDefs` and `P_LoadSegs`. Some work was already queued during setup. These counts describe the lifetime of each installed version. A version can be superseded, or arrive too late to be useful, so low use alone does not justify blacklisting a guest PC.

Meanwhile, `P_CheckSight` at `$00F280` waited 5.28 and 7.29 s before compilation and subsequently ran over 19,500 times in each playback. `R_PointToAngle` at `$007E62` waited 5.18 and 6.26 s for a three-instruction trace that took only 1.3 ms to compile and saw over 11,000 hits. Across all roots, traces containing 33–64 instructions represented about 18–19% of completions and 45–46% of compilation time.

DEMO1 showed the same pressure. Preparing delegates took 2.63–2.65 worker seconds. Of 617 and 603 requests queued during the 35 ticks, 210 and 204 had yet to start by the end. Median queue waits were 189 and 220 ms among successful requests.

### 3. Fallback is concentrated at the start

In four sampled DEMO3 processes, `ExecuteFallbackInstruction` occupied **46–67% of main-thread samples in the first elapsed quarter**, falling to 3–6% in the last quarter. Median shares across entire playbacks were 19.0% on first playback and 2.5% on third. In the least loaded sample, the first 19.3% broke down into 15.1% interpreter work, 2.2% observing hot entry points and 2.0% other fallback work. The sample recorded 4.93 million fallback instructions out of 2.223 billion (0.22%). A small instruction fraction can be expensive.

Both worker audits put `R_StoreWallRange` and `R_RenderSegLoop` at the top of first-playback fallback, together accounting for 658–694 thousand instructions. Their relative importance falls as more traces arrive. The evidence supports early coverage as the priority, although it cannot assign every missed instruction to an individual queue entry.

## What remains warm

* Generated traces and their helpers took a median 77.6% of main-thread samples on playback three. Trace roots in `R_DrawColumn`, `R_DrawSpan` and `R_RenderSegLoop` accounted for 16.5%, 7.4% and 6.6% respectively. The software double routines `__divdf3` and `__muldf3` accounted for 5.7% and 4.8%. These are shares of total main-thread samples. Guest routines also cost QEMU time.
* Batch execution outside generated methods took a median 14.3%. The two audits recorded roughly 48 million successful trace handoffs each. Direct side-exit recording took under 1.1% of samples. Measure the cost of the frequent successful transitions before investing in rarer side exits.
* The worker still spent 3.52–3.69 s compiling during playback three. Only 21 of 409 and 22 of 457 successful requests had a root already compiled during an earlier timed playback. Compilation continues to reach new roots. Repeated compilation of the same roots appears secondary here.
* About **66% of warm fallback instructions** came from three patterns. Long multiply opcodes accounted for about 260,000, three full-format indexed ADD/SUB sites at `$007DF2`, `$007F58` and `$009F9E` for 210,081, and BFTST for 94,703. The hottest BFTST was in `PIT_CheckThing` at `$0225EA`. These counts identify coverage opportunities. Their time savings are bounded by how much fallback and related dispatch they remove.

## Experiments in priority order

1. **Prioritize repeated demand.** In [the compiler queue](../../../Copper68k/M68kJitCore.cs), test reducing the fixed handoff bonus under pressure. Require renewed demand for speculative successors and use recent fallback frequency, aging and estimated compile cost to pick the next request. Track tick 1, tick 35 and queue delay for frequently used roots.
2. **Make first compilation cheaper.** Test smaller initial graphs while the queue is deep. Restrict automatic Tier 0 to Tier 1 expansion for ordinary hot roots and retain larger promotions for demonstrated loops. Track native compilation milliseconds, new handoffs, fallback and third-playback time together. Smaller traces could increase dispatch cost.
3. **Reduce interpreter work while compilation catches up.** Test a reusable decoded path for eligible pending roots. Check instruction boundaries, interrupt handling, exceptions and invalidation against the interpreter. Separately test the three [decoder coverage gaps](../../../Copper68k/M68kDecodedInstruction.cs) above, starting with immediate and memory long multiplies.
4. **Reduce overhead on successful handoffs.** Profile the checks and state transfers in `ExecuteV2BusAccessTraceBatchChain` on the hot rendering loops. Test a shorter common path that keeps all budget, invalidation and boundary checks. Require a measurable improvement across clean warm series.

These are proposed experiments. No production code was changed or speedup assumed. Compare each change independently on the same affinity using the [contention rules](../README.md#detecting-contention-on-the-benchmark-cores), with competing workloads idle.

## Evidence and limits

The [JSON data](doom-round3-profile.json) includes binary hashes, load, queue distributions, phase counters, guest PCs and stack summaries. Test conditions matched the earlier comparison with mask `0x44` (logical CPUs 2 and 6), .NET 11 Release, pinned `-m68040` guest binaries and shareware IWAD, and QEMU 11.1.0 virt with one TCG vCPU. The fresh build and earlier comparison have different build hashes. The standard runs are in `acceptedChecks` and `rejectedChecks`. All timings in the profile sections come from separate diagnostic processes. The sampled driver and split driver used the same unmodified CPU DLL. A separate temporary build added worker timestamps, installed-version hit counters and per-PC fallback counts.

* A fresh process starts with setup outside the timer. Compilations from setup can carry into gameplay. Replays restore guest state and keep compiled code. QEMU splits used debugger stops around the guest tick loop at `$02F8A8` and `$02F8B2`, checking the mailbox at `$818` through tick 35. They include extra continue-to-stop round trips. Copper68k polled after batches of 2,048 instructions. QEMU was timed externally, without native stack sampling.
* Four `dotnet-trace` processes used duration-weighted sampled-thread-time stacks, with 736–1,441 first-playback spans and 5,089–5,571 third-playback spans. The two worker audits used no stack sampler. Host load varied substantially. These profiles estimate where time goes under those conditions. Main-thread categories are exclusive. Trace names use the nearest guest text symbol at entry and can span routines.
* In the worker data, `summary` includes successful requests started and finished within the timed playback. Requests enqueued earlier can contribute. Delays are nearest-rank p50, p90 and p99 in milliseconds. Installation and use refer to traces installed within the same playback. Hits count increases in the installed trace’s promotion counter. The separate `installed` total includes requests crossing the start boundary. Warm opcode groups use masks `$FFC0` with values `$4C00` and `$E8C0`, plus the three indexed PCs checked against the guest disassembly.
* All 46 diagnostic and 22 accepted standard playbacks passed the expected tick and final 64,000-byte framebuffer checks, including SHA-256. All JIT playbacks matched 2,222,798,848 guest instructions for DEMO3 or 35,196,928 for DEMO1. These measurements describe host performance and final output, without establishing hardware cycle accuracy.

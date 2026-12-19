# Doom after round 4 — where the cold playback still loses time

17 December 2026 · PureDOOM DEMO3 · MC68040 guest · Windows x64, Ryzen 5 5600X

## Why only 2.2%?

The [original comparison](doom-jit-round4.md) measured **371 ms saved on 16.701 seconds**. Most of the playback was already running at about QEMU's speed once compiled. The new JIT still spends much of the first pass compiling code while the guest runs. Reducing the compiler's work only saves wall time to the extent that the emulation thread can use the result sooner.

I recalculated the following from the [individual runs](doom-jit-round4.csv), using only accepted DEMO3 processes. Each column gives the median of three processes. Differences between passes or checkpoints are calculated **inside each process** before taking the median.

| Standard series, seconds | Previous JIT | Round 4 JIT | QEMU |
| --- | ---: | ---: | ---: |
| First playback | 16.701 | 16.331 | 11.538 |
| Third playback | 11.496 | 11.531 | 11.506 |
| First minus third | 5.160 | 4.799 | 0.033 |

The first-to-third difference shrank by **361 ms, or 7.0%**. That difference represented about 31% of the previous full playback. Reducing that portion by 7% explains the scale of the 2.2% result. It's a proxy for the cold penalty, including fallback, runtime warmup, cache state and scheduling. The standard cold gap to QEMU is still **4.793 s**, shrinking to **26 ms** on the third pass.

| Separate checkpoint series, seconds | Previous JIT | Round 4 JIT | QEMU |
| --- | ---: | ---: | ---: |
| Start through tick 1 | 1.498 | 1.138 | 0.047 |
| Start through tick 35 | 3.036 | 2.456 | 0.126 |
| After tick 35 through final output | 14.752 | 13.936 | 11.371 |
| Entire instrumented playback | 17.788 | 16.501 | 11.497 |

* Tick 35 came about 17% of the way through the previous instrumented run by elapsed time. The 19.1% improvement there saves **579 ms**, about 3.3% of the previous total. The rest also improved by **817 ms (5.5%)** at the median. One new tail took 14.552 s, slower than the fastest old tail of 14.199 s. There is no consistent late regression. Medians of separate intervals need not add to the median total.
* The instrumented processes improved by **7.2%** overall. Subtracting their 579 ms from the 371 ms in the standard series would invent a 208 ms slowdown. The two sets had different runs and different compilation histories. Even the standard first-playback ranges overlap (16.279–16.725 s and 16.150–16.353 s). Three runs cannot resolve the exact size of a small improvement.
* Against QEMU, **2.330 s** accumulated through tick 35 and another **2.565 s** in the median tail. Round 4 still interpreted **2.944 million** instructions after tick 35, compared with 1.377 million through it. The startup problem extends well into gameplay.

The standard series shows why the counts alone are misleading. Median fallback fell from 6.852 to 4.868 million, saving just **0.089% of 2.223 billion guest instructions**. Each interpreted instruction is expensive, but the savings depend on which instructions were covered. Meanwhile the median number of newly compiled traces rose from 2,610 to 3,022. In the checkpoint processes, successful handoffs rose from 48.36 to 51.33 million. These are potential costs of smaller traces. Neither count measures elapsed time.

## Cold compilation under contention

The host was saturated during this follow-up. The new [diagnostics](doom-round4-profile.json) explain what happens when the worker falls behind. Use the screened series above for speed comparisons. In particular, the fresh runs cannot measure a clean effect of changing graph expansion alone.

**Useful traces can spend seconds in the queue.** The worker runs alongside emulation. Each missed root can keep falling back while earlier requests are compiled. Once a result is available, typical installation delays are tiny compared with the wait to start compiling. Optimizing the planner, draining the queue more often or adding up all the worker seconds would miss this distinction.

The screened checkpoint runs tell the same story about variation. The slowest of the three new runs had the **fewest** fallback instructions (3.80 million) and **most** handoffs (52.48 million). The fastest had 5.01 million fallback instructions and 51.26 million handoffs. Three runs cannot tell us what those extra handoffs cost.

### Most of the worker's time goes to native code generation

| First playback under load | Audit A | Audit B |
| --- | ---: | ---: |
| Successful compilations wholly within playback | 2,861 | 2,684 |
| Planning, worker elapsed | 0.335 s | 0.248 s |
| Building methods and emitting IL | 1.641 s | 1.690 s |
| Preparing delegates | 69.414 s | 62.440 s |
| Share spent preparing delegates | 97.2% | 97.0% |
| CLR compilation timer on that thread | 69.391 s | 62.365 s |
| Median queue wait for matched installations | 11.852 s | 10.689 s |
| Median compilation / completion to installation | 13.64 ms / 49 µs | 13.11 ms / 43 µs |

The worker was inside successful compilations for over 99% of both first playbacks. These are elapsed durations **including descheduling**, so they cannot be projected onto a 16-second idle playback. The proportion spent in `PrepareTraceEntry` or `PrepareCompiledTrace` agrees with the [round 3 profile](doom-round3-profile.md). Both call `RuntimeHelpers.PrepareDelegate`. Eliminating planning alone would affect less than 0.5% of worker time here.

### Useful code arrives late

| First playback | Audit A | Audit B |
| --- | ---: | ---: |
| Fallback instructions through tick 35 | 1.596 M | 1.584 M |
| Additional fallback from tick 35 to 250 | 3.382 M | 3.398 M |
| Remaining fallback after tick 250 | 1.780 M | 2.058 M |
| Requests queued / installed by tick 250 | 1,736 / 841 | 1,736 / 887 |
| Requests queued / installed by final output | 3,155 / 2,785 | 3,144 / 2,608 |

**Ticks 36–250 alone produced about half the fallback** in each audit. By tick 250, 71–74% of all first-pass fallback had already occurred. From tick 35 to 250, new requests outnumbered installations by more than two to one in both runs. The backlog was still growing well beyond the startup checkpoint.

Across setup and playback, `R_StoreWallRange` and `R_RenderSegLoop` led the fallback histogram in both audits, together accounting for 0.93–1.02 million instructions.

The ten-instruction `R_DrawSpan` entry at `$0108BC` took 7.4 and 6.7 ms to compile but waited 9.00 and 9.26 s to start. The CPU interpreted that exact PC **9,702 and 10,343 times while queued**, then entered the compiled version over 12,000 times in each run. Another entry, `R_GetColumn` at `$029ABA`, waited over a second in each audit and later ran more than a million times. These observations identify delayed demand. Installing one entry earlier could redirect execution away from nearby entry points, so avoided misses cannot be summed across roots.

### Which compilations earn their cost?

| Versions matched to installations | Audit A | Audit B |
| --- | ---: | ---: |
| Matched versions | 2,784 | 2,607 |
| Never entered before playback ended | 299 | 279 |
| Entered at most ten times, including zero | 681 | 594 |
| Share of matched compilation time for those versions | 23.4% | 22.2% |
| Versions with over 1,000 hits | 923 | 910 |
| Share of all matched hits for those versions | 99.5% | 99.5% |

Through tick 35, versions with ten or fewer eventual hits took 30.1–34.5% of matched worker time. `P_LoadLineDefs` was the largest such cost in both runs. Most of the low-use versions came from `HotRoot` requests (492 and 396), ahead of handoff requests (182 and 190). In both audits, **76.6–81.2% of the worker time spent on low-use versions came after tick 250**. Short lifetimes can be a symptom of delayed delivery or replacement. The 22–23% figure is not a predicted speedup.

The expensive size range has shifted down since round 3. **17–32 instruction versions took 67–69% of matched worker time**, with 32-instruction versions alone costing 36–38%. A blanket reduction could hurt hot loops. Check whether a shorter first version under queue pressure gets more useful work installed before the guest moves on.

## What the emulation thread does

In the EventPipe sample, `ExecuteFallbackInstruction` occupied **46.5%, 13.2%, 6.1% and 9.6%** of emulation-thread sampled time across successive elapsed quarters of first playback. The first quarter is much longer than the first 35 ticks. This stressed process reached a queue depth of 1,024 and interpreted 16.7 million instructions, versus 4.87 million in the screened standard median. Treat these shares as a picture of the failure mode under pressure.

| Main-thread sample category | First | Third |
| --- | ---: | ---: |
| Generated methods and their helpers | 50.3% | 72.6% |
| Batch execution outside generated methods | 25.7% | 21.3% |
| Fallback including observation | 18.9% | 1.8% |
| Recording out-of-block side exits | 0.7% | 0.6% |
| Other | 4.5% | 3.8% |

First-pass fallback included **14.5%** in the interpreter and **3.8%** observing hot roots. Copy routines (`MemmoveNative` and `BulkMoveWithWriteBarrier`) appeared on 16.9% of first-pass stacks, including paths through `CompleteV2TraceExecution` and `TryResolveAsyncRequest`. These shares overlap the table. A sampled copy frame alone doesn't identify the object or distinguish a native copy from a runtime transition. Verify promotion retries and request copies under light load before changing the queue implementation.

By playback three, `ExecuteV2BusAccessTraceBatchChain` was the leaf in 16.7% of samples. Generated trace roots in `R_DrawColumn`, `R_DrawSpan`, `R_RenderSegLoop`, `__muldf3` and `__divdf3` accounted for 12.0%, 6.4%, 6.3%, 5.7% and 4.8% of total sampled time. Both engines have to do the guest's rendering and math. These samples describe Copper68k's work and cannot establish how much each routine contributes to the difference from QEMU.

## What to test next

1. **Prioritize repeated misses while a request waits.** Track recent fallback visits per pending root and use them to promote small, frequently needed entries. Check the existing repeated-demand ceiling and FIFO ties before changing priorities. Measure missed visits while queued, especially in the renderer.
2. **Reduce the cost of the first native version.** Compare a shorter Tier 0 limit under backlog with today's 32 instructions, then promote on demonstrated use. Measure both native preparation and successful handoffs. Short traces can just move the expense to dispatch.
3. **Recheck stale demand before compiling.** Age out low-demand setup and level-load requests when new gameplay work arrives. Keep them eligible for later requests. Count unused versions, queue delays and repeat-playback regressions. A late installation with zero uses can still represent an important earlier miss.
4. **Avoid repeated promotion work for pending targets.** Count promotion attempts per installed version and measure the cost of pending lookups, priority updates and copies. Test coalescing those checks while preserving invalidation, retry and priority updates. Confirm a benefit on first and third playback before targeting rarer side exits.

Use interleaved, contention-screened standard processes for decisions. Collect tick 35, tick 250 and final output in a parallel diagnostic series with the same builds. Keep the full playback and the fallback count as separate metrics.

## How to read the data

The [diagnostic data](doom-round4-profile.json) contains the original per-process values and medians, plus fresh instrumented runs. `baseline` and `candidate` identify the previous and round 4 JIT builds. Rebuilding the two CPU assemblies reproduced the SHA-256 values in the round 4 comparison. All timing probes and counters were confined to private builds. The standard benchmark, JIT and website are unchanged.

* Same pinned guest, 2,134 ticks, 64,000 output bytes and SHA-256 `51cc6263bbadaecf80f8d95c519c4e88ea46ca036d0a8a4efee10e2e9f229aae`. Each Copper68k playback executed 2,222,798,848 guest instructions. The timed phase excludes guest setup but includes level loading. Setup requests can still be queued at the start. This is host performance for an emulated 68040.
* Fresh diagnostics used affinity 0x44, .NET 11 Release, two visible processors and one compiler worker. Background CPU load prevented the idle preflight from passing. I recorded separate stress diagnostics with the idle wait disabled in the private launcher. Recorded host utilization was 100% in every monitored process. The EventPipe sample used a separate profiler launcher without host telemetry. **None of these new runs enters the speed comparison.** The QEMU comparison uses the original screened timings. There is no native QEMU stack attribution.
* `checkpoints` are cumulative deltas from a marker just before the playback timer. Reading counters at that marker adds a small offset. Use `seconds` for the whole playback. Checkpoints sample the guest tick word at batch boundaries, with up to 2,048 instructions per batch. `peak` is the maximum queue depth including setup. `queued` and `completed` count new requests and results drained, so their difference measures net changes, not absolute queue depth. `fb` counts fallback instructions, `hand` counts successful handoffs and `compiledMs` sums truncated per-request milliseconds.
* `workerAudit` records successful work started and finished within the first playback. Stage boundaries are worker start, plan ready, IL emitted and delegate prepared. `j` is the separate per-thread CLR compilation timer. Each reuse cohort matches completion to the next installation with the same root and V2 instruction count, checked for duplicate matches. Hits count entries into that version through final output. Reported queue delays include earlier setup requests. `medianP90` is in seconds. `mostWaiting` and `mostUsedDelayed` list root, reason, size, queue seconds, compilation milliseconds, interpreted root visits while pending and later hits for requests queued during playback with at least one second of wait. The fallback symbol histogram includes setup.
* `stackProfiles` weights EventPipe `CPU_TIME` spans by duration in non-inlined wrappers for the three passes. The first and third had 1,101 and 1,355 spans. Generated methods include callees. Root names come from the nearest preceding text symbol in the pinned guest ELF. Helper, leaf, copy and overlap percentages are not independent. Heavy contention, sampling, inlining and dynamic code limit precision.

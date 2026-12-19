# Doom JIT comparison, round 4 · 17 December 2026

**The largest improvement came during level loading.** Full DEMO3 reached tick 1 in 1.138 s instead of 1.498 s and tick 35 in 2.456 s instead of 3.036 s. A complete cold playback saved 0.371 s (2.2%). Third-playback times were within 0.4% across all three engines.

## Standard runs

The baseline is the local JIT from [round 3](doom-jit-round3.md), rebuilt before this change. All three engines ran again on this machine. Use the same-session results below for comparison. Percentages describe the change in elapsed time from the baseline JIT. Negative values mean less time.

| Workload | Previous JIT | New JIT | Change | QEMU |
| --- | ---: | ---: | ---: | ---: |
| DEMO3 first playback | 16.701 s | 16.331 s | −2.2% | 11.538 s |
| DEMO3 second | 11.849 s | 11.638 s | −1.8% | 11.350 s |
| DEMO3 third | 11.496 s | 11.531 s | +0.3% | 11.506 s |
| DEMO1 first 35 ticks | 2.033 s | 1.930 s | −5.0% | 139.7 ms |
| DEMO1 warm 35 ticks | 254.1 ms | 233.8 ms | −8.0% | 136.5 ms |

Each row is a median across three fresh processes per engine. For warm DEMO1 each process contributes its median of zero-based passes 3–7. DEMO1 varies enough that the direction of the warm change depends on aggregation. Pooling all 15 warm observations per engine gives 244.0 ms before and 261.1 ms after (+7.0%). The short test does not establish a reliable warm speedup.

| Standard runs, seconds | Previous JIT | New JIT | QEMU |
| --- | --- | --- | --- |
| DEMO3 first | 16.725, 16.279, 16.701 | 16.331, 16.353, 16.150 | 11.538, 11.493, 11.544 |
| DEMO3 third | 11.565, 11.438, 11.496 | 11.531, 11.509, 11.650 | 11.738, 11.460, 11.506 |
| DEMO1 first | 2.033, 1.509, 2.033 | 1.198, 2.016, 1.930 | 0.140, 0.142, 0.139 |
| DEMO1 warm | 0.254, 0.276, 0.220 | 0.288, 0.214, 0.234 | 0.136, 0.140, 0.137 |

The standard first-playback ranges overlap. The new JIT still takes **4.79 s longer than QEMU on cold DEMO3**, falling to 26 ms on playback three. Including guest setup, the median per-process sum of setup and first playback fell from 17.971 to 17.348 s for DEMO3 and 4.693 to 4.132 s for DEMO1. Neither sum includes host process startup.

## Cold compilation and the first 35 ticks

A separate instrumented process recorded checkpoints inside the full DEMO3 guest. These cumulative times include level loading. The shorter DEMO1 workload in the standard table runs a different demo and does its first tick during setup.

| DEMO3 checkpoint | Previous JIT | New JIT | Time saved | Speedup | QEMU |
| --- | ---: | ---: | ---: | ---: | ---: |
| Tick 1 | 1.498 s | 1.138 s | 24.0% | 1.32× | 47.4 ms |
| Tick 35 | 3.036 s | 2.456 s | 19.1% | 1.24× | 126.0 ms |
| End of instrumented playback | 17.788 s | 16.501 s | 7.2% | 1.08× | 11.497 s |

All three new-JIT tick-35 samples (2.315–2.565 s) beat the fastest baseline (2.811–3.160 s). The checkpoint runs and standard runs are independent. Compare the standard series for full-playback performance.

| Median first-playback counter in checkpoint runs | Previous JIT | New JIT |
| --- | ---: | ---: |
| Fallback instructions by tick 1 | 940,825 | 815,428 |
| Fallback instructions by tick 35 | 1,515,932 | 1,376,838 |
| Compilation requests queued | 3,416 | 3,091 |
| Peak queue depth including setup | 880 | 660 |
| Graphs expanded on the worker | 1,467 | 178 |
| Tier 0 installations | 1,507 | 2,906 |
| All installations | 2,986 | 3,087 |
| Reported worker compilation time | 16.220 s | 14.430 s |
| Successful trace handoffs | 48.36 M | 51.33 M |

Smaller initial traces reduced worker time and queue depth. They also required about 6% more successful transitions between traces. That tradeoff may explain some of the difference between startup and steady-state gains. The worker counter sums whole milliseconds per completed request, can include requests that began during setup, and overlaps emulation. It is an approximate measure of compiler work, separate from elapsed time or native preparation alone.

In the standard DEMO3 runs, median fallback instructions fell from 6,852,203 to 4,868,018 (−29.0%) on playback one and 856,933 to 318,967 (−62.8%) on playback three. The latter saves only 0.024% of all guest instructions. The timings measure all four changes together.

## Implementation

The [previous profile](doom-round3-profile.md) identified four areas.

1. The [asynchronous queue](../../../Copper68k/M68kJitCore.cs) stops speculative successor prequeues with eight or more pending requests on direct-RAM 040 cores. A new handoff target then needs repeated demand, loses the fixed priority bonus and can gain priority from later hot-root observations. Equal priorities retain FIFO order.
2. Under the same pressure, ordinary hot roots start at Tier 0 without automatic graph expansion. Loop promotions remain eligible for larger graphs.
3. The [040 fallback](../../../Copper68k/M68kAdvancedTimingInterpreter.cs) reuses the predecoded integer dispatch tables after fetching the opcode. Instruction fetch, continuation handling and operand accesses stay on the interpreter path. The [decoder](../../../Copper68k/M68kDecodedInstruction.cs) and V2 emitter now support static register BFTST, additional immediate and memory long multiplies, and direct full-format indexed ADD.L and SUB.L sources.
4. The direct handoff cache checks a packed source and target key and clears only the matching entry on invalidation. The common path keeps the budget, state, generation and mapping checks. The slower dictionary, compilation and exit handling runs in a separate method.

## Reproduction and checks

[Raw runs and CPU telemetry](doom-jit-round4.csv) include 27 accepted processes (108 playbacks) and 35 excluded processes (124 playbacks). Select `accepted=1` for every comparison. The `local` column only records the per-core and off-CPU limits. Some diagnostic runs started deliberately under load after the three preflight windows were recorded. None of those runs entered the results. The accepted processes passed the [standard checks](../README.md#detecting-contention-on-the-benchmark-cores), with peak sibling use at most 45.45%, peak unrelated use on the selected CPUs at most 24.73%, and worst off-CPU fraction at most 11.33%.

* Windows x64, Ryzen 5 5600X, affinity `0x44` on logical CPUs 2 and 6, .NET 11 Release, `DOTNET_PROCESSOR_COUNT=2`, one background compiler, QEMU 11.1.0 virt with a single TCG vCPU. Engine order rotated between independent series. Guest RAM and CPU state reset between playbacks while compiled code remained available.
* Both JITs used the same standard driver. A second shared driver read the tick mailbox after batches of 2,048 guest instructions, recorded the first and 35th tick and collected compiler counters. QEMU used debugger stops around the same guest loop at `$02F8A8` and `$02F8B2`. Multiple continue-to-stop round trips add overhead in that probe. Standard QEMU uses one timed continue-to-stop round trip.
* The pinned `-m68040` PureDOOM images and shareware IWAD matched the input hashes. All recorded playbacks matched the reference ticks and 64,000-byte framebuffer SHA-256. Every JIT playback matched 35,196,928 guest instructions for DEMO1 or 2,222,798,848 for DEMO3. These checks cover host throughput and final output, without establishing hardware cycle accuracy.

The full CPU run passed 7,561 tests and skipped 109. Its only failure was the initial version of the new queue test. I corrected the fixture to separate loop entries beyond the sampling window and stamp snapshots with the page base. With the same CPU DLL, the corrected build passed all 192 focused tests, including five additional successful runs of the queue test, and the non-synthetic suite passed 6,473 with 19 skipped. All 14 benchmark harness tests passed.

| Binary | SHA-256 |
| --- | --- |
| Previous Copper68k.dll | `873313e08ba0d8e03dd93edc20860f989c4a2d476ff4d42133c558ec26726885` |
| New Copper68k.dll | `d24d533b2e92072f20889002ee7a89661b88e335afc87a4dad9169ec3042d87d` |
| Standard driver | `7a8d59d366d110e214ee183d79d4b68f66aa14c8f1287735ef3e9bc5d09ece14` |
| Checkpoint driver | `4aee06af76c0e1228dba09c58c2cb43e8f3b9bea77c22959135700d4ee7ffa7f` |
| QEMU | `c53520b74010e112abfdeb845ca6095df167747f38b08f0252b114af06b935c8` |

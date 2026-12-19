# Doom after the 1.5.36 JIT optimizations

**17 December 2026.** Warm-up explains most of the initial gap to Musashi and about half the gap to QEMU. On a replay the remaining gap is concentrated in compiled rendering, trace transitions and a smaller group of unsupported instructions.

## Fresh comparison

All three engines ran the same `-m68040` guest images and the same shareware IWAD. The [accepted runs](doom-engine-profile.csv) use the [application protocol](../README.md#engine-comparison). Lower elapsed times are better.

| CPU affinity | Workload | Optimized Copper68k | Musashi | QEMU |
| --- | --- | ---: | ---: | ---: |
| 0xC00, sibling threads | DEMO1 warm | 611.9 ms | 281.3 ms | 141.4 ms |
| 0xC00, sibling threads | DEMO3 fresh | 49.69 s | 18.11 s | 12.12 s |
| 0x500, separate cores | DEMO1 warm | 414.3 ms | 281.9 ms | 139.4 ms |
| 0x500, separate cores | DEMO3 fresh | 32.70 s | 18.00 s | 11.37 s |

Giving the emulator and compiler access to separate physical cores reduced Copper68k’s fresh DEMO3 time by 34%. Musashi and QEMU still ran 1.82× and 2.87× as fast in that pair of tests. The same optimized source previously recorded [29.19 seconds](README.md) with two cores. The difference matters when interpreting small changes.

## Replaying the same full demo

A second series restored guest state between playbacks while keeping each engine process alive on `0x500`. Times in seconds are for the full 2,134 ticks.

| Engine | First | Second | Third |
| --- | ---: | ---: | ---: |
| Copper68k | 28.95 | 19.76 | 19.49 |
| Musashi | 18.16 | 18.15 | 18.04 |
| QEMU | 11.39 | 11.35 | 11.32 |

By playback three, **87% of the initial gap to Musashi and 54% of the gap to QEMU disappeared**. Copper68k still needed 1.45 s more than Musashi (+8%) and 8.16 s more than QEMU (+72%). It compiled another 384 traces on that pass. The 9.47 s change from first to third includes all warm-up effects, including native JIT compilation, trace installation and promotion. It cannot be attributed entirely to any one of them.

## Why first playback is expensive

In a separate two-core EventPipe profile, 64.5 million of 2.223 billion instructions (2.90%) ran through the interpreter. [Fallback](../../../Copper68k/M68kJitCore.cs#L2616) took **32.3% of sampled main-thread time**, falling from 62% in the first quarter of elapsed time to 13% in the last. The four quarters cover different parts of the demo.

* **Useful loops wait for compilation.** In a separate per-address run, 63.5 million of 76.4 million fallbacks were on instructions accepted by the V2 decoder and operation checks. `R_DrawSpan` alone accounted for 42.0 million on first playback and zero by the third. The loop entry at `0x0108A4` reached the compilation request path 173,095 times. Its installed Tier 1 trace took about 5 ms to compile and executed 193.6 million guest instructions. The request count includes duplicate requests.
* **A large fraction of work sees little reuse.** Of 5,241 traces installed during that first playback, 941 never ran before it ended. Another 858 ran fewer than ten times. Together these accounted for 8.7 of 27.6 seconds of recorded worker compilation time. Some may be useful later. The same run installed 56 promotions that executed 963 million instructions.
* **Preparing native code keeps the worker busy.** In the two-core sample, 92% of the worker’s sampled managed time during playback was under [PrepareDelegate](../../../Copper68k/M68kJitCore.cs#L3844). The worker completed 4,961 compilations and failed three. Peak queue depth increased by 903 during playback. The worker runs concurrently, so its time overlaps playback. GC pauses totaled 0.13 seconds. Handling exits outside compiled blocks took about 1% of the emulation thread, down from [10.5% in 1.5.36](../doom-profile-1.5.36.md) on sibling threads. The optimized sibling-thread profile also put that path below 1%.

[ObserveHotRoot](../../../Copper68k/M68kJitCore.cs#L3455) removes the hit count at the 16-hit threshold. Each ordinary request then starts with the same priority of 32. [Other request classes get bonuses](../../../Copper68k/M68kJitCore.cs#L16882) and [a duplicate updates a pending request only for a higher priority](../../../Copper68k/M68kJitCore.cs#L19662). A rapidly repeating loop can therefore keep requesting compilation without moving ahead in the queue.

### Test of queue priority

I ran a temporary instrumented build in control, boost, boost, control order on two cores. The boost added `min(32768, 128 × requests at this PC)` to the hot-root priority input. The counter included duplicates and reset after setup. Each case started a fresh process.

| Setting | Seconds | Interpreter fallbacks | In R_DrawSpan | Worker failures |
| --- | ---: | ---: | ---: | ---: |
| Control | 29.44 | 55.83M | 7.70M | 3 |
| Boost | 28.23 | 16.28M | 80,068 | 29 |
| Boost | 27.68 | 16.64M | 97,341 | 29 |
| Control | 29.26 | 57.85M | 8.02M | 3 |

Mean fallbacks fell **71%** while mean elapsed time fell only **4.8%** (29.35 → 27.96 s). All-thread .NET compilation time stayed high at 29.1 s on average with the boost, against 30.3 s for controls. Fewer interpreter entries alone did little to reduce total compilation work. This small experiment supports prioritizing hot roots alongside reducing low-use compilation. The timing effect needs replication given run-to-run variation and extra instrumentation. No production code was changed.

## Where warm execution time goes

Approximate shares of Copper68k main-thread time. Each stack appears in one row. The warm DEMO3 sample uses playback four in a separate process.

| Stack category | First, siblings | First, two cores | Warm, two cores |
| --- | ---: | ---: | ---: |
| Generated traces and their helpers | 43.3% | 44.4% | 67.4% |
| Batch execution outside generated code | 9.9% | 10.6% | 13.2% |
| Interpreter fallback, including root observation | 33.8% | 32.3% | 11.8% |
| Recording out-of-block exits | 0.4% | 1.0% | 1.2% |
| Other, including driver and inlined work | 12.6% | 11.6% | 6.4% |
| Sampled stack spans | 2,223 | 844 | 9,141 |

Closing the warm QEMU gap requires cutting about **42%** of elapsed time. Even eliminating the entire directly sampled fallback path would leave most of this gap. Supporting more instructions could also reduce trace transitions.

* **Generated rendering code.** Traces rooted in `R_DrawColumn` (13.3%), `R_DrawSpan` (7.4%), `R_MakeSpans` (4.9%) and `R_RenderSegLoop` (4.4%) represent 30% of total warm samples. Software floating-point helpers `__divdf3` and `__muldf3` add 7.8%. In the separate address probe the first two renderers executed 1.09 billion guest instructions. Their pixel loops at `0x00FF7E` and `0x0108A4` perform indexed texture reads, color lookups and byte stores. Check the generated native code for redundant address, memory and flag work here. These shares include useful computation.
* **Register saves and restores.** A `MOVEM` helper appears in **9.8%** of warm samples, overlapping the function totals above. The [general transfer loop](../../../Copper68k/M68kJitCore.cs#L14488) accounts for 7.2% including callees. It scans 16 mask bits. The [bulk longword path](../../../Copper68k/M68kJitCore.cs#L14551) excludes predecrement stores such as the save at `R_DrawColumn` entry. Test specialized constant masks and a guarded stack path while preserving register order, aliasing and fault behavior.
* **Trace transitions.** [ExecuteV2BusAccessTraceBatchChain](../../../Copper68k/M68kJitCore.cs#L2334) was the innermost managed frame in 9.4% of samples. The warm pass recorded 58.8 million trace hits, 46.1 million handoff attempts and 43.6 million executed handoffs. Most links work. Measure the cost of each successful transition, including register writeback and memory completion. The pass also materialized flags 165 million times and flushed direct writes 116 million times. Those counts do not isolate their individual costs.

### Which instructions still fall back?

In the per-address run, the third playback had **12,886,487 fallbacks** (0.58% of guest instructions). Only 42,539 passed both the decoder and V2 checks. Classification used the guest instruction bytes at each recorded PC after the timed pass.

| Group | Count | Share of fallbacks |
| --- | ---: | ---: |
| Long multiply | 4,006,381 | 31.1% |
| Long divide | 1,753,575 | 13.6% |
| LINK.W / UNLK | 3,639,510 | 28.2% |
| Effective addresses rejected by the decoder | 3,298,359 | 25.6% |
| Other, including supported instructions | 188,662 | 1.5% |

[The decoder](../../../Copper68k/M68kDecodedInstruction.cs#L425) handles a single 32-bit multiply result. In `R_RenderSegLoop`, the wide signed multiply at `0x02A21A` and unsigned divide at `0x02A260` each fell back 1,261,482 times. Two indexed stores at `0x02A1F0` and `0x02A3F8` accounted for another 1.29 million. This function alone accounted for 4.25 million fallbacks and 11.23 million compiled trace calls. `R_MapPlane` added 2.24 million fallbacks. The table measures frequency. Individual instructions vary in cost.

## Recommended order

1. **First playback** — combine demand-based priority with cheaper initial compilation. Defer expensive plans for traces with little evidence of reuse. Measure worker time, installation delay for hot roots and full playback time across several fresh processes.
2. **Warm playback** — target `R_RenderSegLoop` with long multiply and divide, then indexed stores and LINK/UNLK. Test exception paths and condition codes against the interpreter. Measure whether longer traces also cut batch overhead.
3. **Closing the QEMU gap** — specialize MOVEM transfers and inspect generated code for the two pixel loops. Measure each change independently on a warmed full demo. Fallback counts alone were a poor predictor of elapsed time in the priority test.

## Measurement notes

* Ryzen 5 5600X, Windows x64, .NET 11 Release, `DOTNET_PROCESSOR_COUNT=2`. Copper68k used the optimized working tree based on `764007a9`, described in the [release comparison](README.md#what-changed). Musashi used the pinned 313ebf1 source rebuilt with Zig 0.14.1 at `-O3`. QEMU used the [pinned 11.1.0 binary](../results/1.5.36/engines.json), virt machine and TCG, including the debugger continue-to-stop round trip. Only Copper68k had internal profiling.
* All 63 accepted passes matched the expected tick range and 64,000-byte final framebuffer SHA-256. Two busy process runs were discarded and repeated using the [idle limits](../run.py). Each process required three consecutive two-second windows at or below 5% CPU, mean load at most 25% and peak at most 45%. DEMO1 is the median of zero-based passes 3–7 of eight at 35 ticks each. Standard DEMO3 has one fresh process per engine and affinity. Setup, output retrieval and hashing are outside the timer.
* The [profile evidence](doom-profile-evidence.json) contains separate diagnostic runs outside the idle comparison. The driver marked playback phases and recorded counter deltas. EventPipe used `dotnet-trace` with `dotnet-sampled-thread-time,dotnet-common`. Shares weight Speedscope `CPU_TIME` stack spans by duration. Sampling is coarse and sensitive to inlining. Guest symbols come from the ELF symbol table. A trace can cross function boundaries. Root attribution identifies where a trace started.
* In the JSON, `two` and `demo3` are fresh DEMO3 on separate cores and sibling threads respectively. `hot` profiles the fourth two-core DEMO3, and `doom` profiles warm sibling-thread DEMO1. `repeat` records counters without sampling. `long` and `short` add per-PC counters for DEMO3 and DEMO1. `priority0` and `priority1` are the controls and boosted runs with suffix `b` for their repeats. Pass numbers start at zero. Times are seconds except fields marked in milliseconds. Installed trace calls and work count only use within the installation pass. Worker milliseconds are recorded at integer precision.

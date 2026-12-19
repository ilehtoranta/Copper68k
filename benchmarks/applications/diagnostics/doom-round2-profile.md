# Doom after the second JIT changes, 17 December 2026

**QEMU finished the third DEMO3 playback 4.41 seconds sooner.** The strongest lead is a missed direct RAM path. The JIT recognizes just 1 MiB of the benchmark’s 16 MiB contiguous zero-wait mapping. The guest stack, textures and framebuffer can all lie outside that first bank. In a diagnostic run, covering all 16 MiB reduced median warm time from **15.69 to 12.74 s**. That is a 19% reduction in the same process. The production JIT is unchanged.

## Same guest on two physical cores

| Workload | Copper68k JIT | QEMU TCG | JIT time / QEMU time |
| --- | ---: | ---: | ---: |
| DEMO3 first playback | 21.634 s | 11.893 s | 1.82× |
| DEMO3 second | 16.365 s | 11.802 s | 1.39× |
| DEMO3 third | 16.181 s | 11.771 s | 1.37× |
| DEMO1 first 35 ticks | 2.148 s | 140.2 ms | 15.32× |
| DEMO1 warm 35 ticks | 312.6 ms | 138.5 ms | 2.26× |

[All 22 standard measurements](doom-round2-vs-qemu.csv) passed the application suite’s host-load, tick and final framebuffer checks. Each engine ran one process per workload. The first playback includes level loading in DEMO3. Replays restore guest state and keep compiled code. DEMO1 warm is the median of zero-based passes 3–7. There is substantial spread in that short test. The most useful comparison is the third full playback, where Copper68k needs a **27.3%** time reduction to catch QEMU.

## Where the time goes

The table gives medians from three separately sampled Copper68k processes (`a1`–`a3`). It partitions main-thread samples. Rounding and independent medians can change the total slightly.

| Main-thread work | First DEMO3 | Third DEMO3 |
| --- | ---: | ---: |
| Generated traces and their helpers | 66.8% | 83.0% |
| Batch execution and dispatch outside traces | 12.1% | 11.5% |
| Fallback, including hot-root observation | 14.4% | 2.1% |
| Recording out-of-block exits | 1.0% | 0.7% |
| Other | 5.7% | 2.8% |

**Cold compilation still matters.** The JIT saved 5.45 s between first and third playback, versus 0.12 s for QEMU. The difference in these two improvements accounts for 5.33 s of the 9.74 s fresh gap. This includes all warm-up effects. Fallback took 45.6% of sampled main-thread time in the first elapsed quarter and 2.6% in the last. The background compiler spent about 94% of its sampled time in `PrepareDelegate`. Across all threads .NET reported 23.8–27.0 s of compilation during the first playback, overlapping execution. That time cannot be added to wall time. The standard run compiled 3,269 traces on the first pass and 375 on the third.

**Warm execution is dominated by compiled code.** Only 855,815 of 2,222,798,848 guest instructions fell back on the third standard playback (0.0385%). Generated methods themselves were the leaf in 63.1% of warm samples. Grouping by the guest function containing the trace entry gives the following breakdown, including helpers called under each trace.

| Trace roots | Warm main-thread share |
| --- | ---: |
| `R_DrawColumn` | 16.6% |
| `R_DrawSpan` | 10.2% |
| `R_MakeSpans` | 5.7% |
| `R_RenderSegLoop` | 5.6% |
| `__divdf3` and `__muldf3` | 5.0% and 4.8% |

Traces can cross function boundaries. These shares overlap the helper costs below. They describe Copper68k’s time, so they cannot assign a fraction of the gap to QEMU.

## Largest actionable costs

### 1. The fast path misses the stack and much of RAM

[BenchmarkBus](../../../Copper68k.Benchmarks/Program.cs#L1990) exposes 16 banks with offsets 0, 1 MiB, 2 MiB and so on. [JIT initialization](../../../Copper68k/M68kJitCore.cs#L762) extends the first window only over aliases at offset zero. [Doom starts the stack](../../../Copper68k.Benchmarks/ApplicationGuest.cs#L10) at `0xfff000`. That fails the range checks in [direct MOVEM.L](../../../Copper68k/M68kJitCore.cs#L14701) and [direct return-address transfers](../../../Copper68k/M68kJitCore.cs#L16212), also used by LINK and UNLK. The alternative bulk MOVEM helper excludes predecrement saves. Ordinary banked access still works.

Methods with MOVEM in the name occur in 11.7% of warm stacks. `ExecuteMovemTransfersForV2Batch` alone accounts for 6.1% as the leaf, and `PushInstructionStackLong` for another 2.4%. Both drawing functions begin with a five-register MOVEM save.

I used a temporary driver to verify the bank kinds, zero wait states, linear offsets and array bounds, then set the instance’s `_zeroWaitRamLength` and `_zeroWaitRamMask` after setup. This changed only how much of the existing map qualified for the fast path. In `window2` the limits in MiB were 1, 1, 1, 8, 16, 16, 8, 1. Host CPU averaged 13.24% and peaked at 29.91%. The first attempt (`window1`) started at 99% host CPU and is retained only as load evidence.

| Window | Warm DEMO3 playbacks in order within each setting | Median |
| --- | --- | ---: |
| 1 MiB, original | 15.69, 18.70, 15.41 s | 15.69 s |
| 8 MiB, still below stack | 15.28, 15.21 s | 15.24 s |
| 16 MiB, includes stack | 12.88, 12.60 s | 12.74 s |

The largest step came from including the upper half of RAM. The 16 MiB median was **2.50 s faster than 8 MiB** and **2.95 s faster than 1 MiB**. Even against the fastest 1 MiB control the saving was 2.67 s. The five tracked renderer roots retained the same tiers, lengths and hit deltas during passes 2–7. Comparing passes 5 and 6, the wider range recorded 76.6 million more direct reads and 76.8 million more direct writes. Completion flushes actually increased by 11.8 million. The guest instruction count stayed the same. The upper half also holds the IWAD, so the full saving cannot be assigned to the stack alone.

A second process (`fullram`) reversed the order under the sampler. Warm 16 MiB playbacks took 13.22 and 13.20 s. Narrowing to 1 MiB raised this to 16.16 and 16.47 s. Restoring 16 MiB brought it back to 13.62 s. On the third playback, MOVEM-related samples fell from the usual 11.7% to 5.0%, with the general `ExecuteMovemTransfersForV2Batch` path down from 8.2% to 0.8% inclusive. The column and span roots still accounted for 27.9% together, software double multiply and divide for 11.2%, and batch execution outside traces for 14.5%.

A production fix should recognize linear offsets separately from mirrors. Validate the backing array extent, preserve the correct address mask, and retain MMU, alignment, page, dirty-write and code invalidation checks. Test mixed maps, partial banks, mirrors and fault boundaries before enabling it.

### 2. Generated pixel loops and arithmetic

I timed the original DEMO3 functions in place with a small 68040 caller and fixed inputs. This isolates short repeated calls, long pixel runs and software double arithmetic. Times are medians of the last three of five passes, in milliseconds. “Low” changes only the initial guest stack pointer from `0xfff000` to `0x0ef000`.

| Repeated guest work | JIT | QEMU | JIT low | QEMU low |
| --- | ---: | ---: | ---: | ---: |
| 1.25M columns × 4 pixels | 712 | 141 | 448 | 154 |
| 1.25M spans × 4 pixels | 923 | 178 | 546 | 164 |
| 100k columns × 128 pixels | 436 | 98 | — | — |
| 100k spans × 128 pixels | 716 | 141 | — | — |
| 120k pairs of `__muldf3` and `__divdf3` | 706 | 113 | 617 | 109 |

Low-stack placement cut the JIT’s four-pixel column and span times by 37% and 41%. Even with the stack covered, those loops took about 3× QEMU’s time. Long pixel loops and the guest’s software arithmetic also show substantial differences. Profile the emitted code for repeated indexed byte accesses, shifts and condition-code updates after addressing the RAM window. A software divide routine is a sequence of guest instructions, so its root share does not measure time in the host divide helper.

The initial 128-pixel column test was repeated after QEMU’s process averaged 49.7% host load. All reported routine processes averaged at most 25%. The caller replaced the entry at `0x1000` with a jump to `0x100000`. The [evidence](doom-round2-profile.json) includes the assembly for each case. Each probe matched the other engine’s output on all passes, and high/low stack pairs matched each other in output and JIT instruction count. One fallback instruction remained on each final JIT pass. These repeated inputs favor stable control flow and hot data. Their ratios cannot be extrapolated to a whole game.

### 3. Dispatch between traces

[The bus-access batch loop](../../../Copper68k/M68kJitCore.cs#L2340) alone was the leaf in 9.5% of warm samples. In `a2` there were 53.67 million trace hits and 48.03 million handoffs executed out of 48.11 million attempted. The frequency of successful transfers makes their per-transfer cost worth measuring. Look at keeping hot backward branches inside generated loops and reducing state synchronization on proven in-trace paths. There were 163 million flag materializations and 118 million direct RAM write completion flushes. These counts measure frequency. They do not establish the cost of each operation.

## Why was one warm series so slow?

**Core contention reproduced the magnitude of the outlier. The original cause remains unconfirmed.** The [archived process](doom-jit-round2.csv) starting at 11:39:02 Helsinki time was slow from the first playback (32.16, 26.97, 27.63 s). The other two finished in 15.46 and 15.36 s on their third playbacks. The outlier had the same output, tick and instruction counts, 866,778 fallbacks versus 878,595 and 865,361, and 371 new compilations versus 402 and 389. There is no sign of a large return to interpretation. Its whole-process host CPU mean was 15.4% and peak was 41.0%. The archived CSV lacks per-thread time, core occupancy, frequency and generated-code snapshots.

In the new `sharing` test the process had the same two-core affinity. After the first playback the main thread stayed on logical CPU 8. A single busy thread ran on the sibling or on CPU 8 itself for alternating playbacks. The driver restored guest state between playbacks and kept compiled code.

| Zero-based pass | Competing thread | Wall | Main-thread CPU | Windows thread cycles, billions | Fallback instructions |
| --- | --- | ---: | ---: | ---: | ---: |
| 2 | None added | 15.91 s | 15.84 s | 58.7 | 869,020 |
| 3 | CPU 9, same physical core | 27.15 s | 27.05 s | 100.0 | 816,121 |
| 4 | None added | 15.81 s | 15.77 s | 58.1 | 787,972 |
| 5 | CPU 8, same logical CPU | 33.93 s | 16.63 s | 61.2 | 767,481 |
| 6 | None added | 15.81 s | 15.77 s | 58.4 | 752,716 |

With a busy SMT sibling the emulator stayed scheduled but took **71% longer** than the average of its adjacent controls. When sharing the same logical CPU, it spent 17.31 s off CPU. Both effects reversed immediately. The five selected renderer roots kept identical tiers, lengths and hit deltas across all five playbacks. Trace snapshots report changes in `PromotionHits` since the previous playback ended and include intervening setup. Total timed trace hits varied by less than 0.5%, GC pauses stayed below 28 ms, and compilation counts declined. The diagnostic process still averaged only 14.73% CPU with a 38.09% peak. These readings stayed below both thresholds. These thresholds can miss contention on one core of this 12-logical-CPU host.

A separate sampled playback under background load (`a4`) took 22.93 s with 21.47 s of main-thread CPU. Its five renderer roots also matched the faster profiles. Some other traces did vary. For example, `__divdf3` at `0x02fed0` was tier 0 in the fastest sampled replay and tier 3 in the slowest. These checks make a renderer tier change a weaker explanation for the new slowdowns. They cannot rule out a code-generation or host power-state difference in the historical process.

For future comparisons, keep the full series, repeat in independent processes and report the median and range. Record main-thread CPU and wall time per playback, utilization on both siblings of each selected physical core, and trace snapshots whenever a replay diverges. CPU time alone would have missed the sibling effect. Windows `QueryThreadCycleTime` counts describe the host thread. They cannot establish guest cycles or clock speed.

## Measurement details

The [previous comparison](doom-jit-round2.md) describes the four JIT changes. This run used a fresh Release build of the same working-tree CPU sources based on `764007a9`, Windows x64, Ryzen 5 5600X, .NET 11, `DOTNET_PROCESSOR_COUNT=2`, affinity `0x500` (logical CPUs 8 and 10), the pinned `-m68040` PureDOOM guest and shareware IWAD, and [QEMU 11.1.0](../results/1.5.36/engines.json) on virt with TCG. Standard runs required three consecutive two-second preflight readings ≤5%, process mean ≤25% and peak ≤45% host CPU. Setup, readback and hashing are outside timing. QEMU includes the debugger continue-to-stop round trip.

[Diagnostic data](doom-round2-profile.json) include binary hashes, per-playback deltas, selected trace snapshots, profiles and routine timings. The same CPU DLL ran throughout. Separate temporary drivers added phase markers, counters, affinity or RAM probes. `dotnet-trace` sampled-thread-time stacks were weighted by duration within playback markers and grouped using the guest ELF symbols. The QEMU comparisons use elapsed time on the same guest and on isolated routines. No QEMU native stack attribution is assumed. Sampled and experimental runs include tracing overhead or deliberately different conditions and are excluded from the standard table.

All full diagnostic playbacks matched the reference 2,134 ticks, 64,000-byte final framebuffer SHA-256 and Copper68k instruction count. These checks cover final output and host throughput. They do not establish cycle accuracy or correctness for other memory maps.

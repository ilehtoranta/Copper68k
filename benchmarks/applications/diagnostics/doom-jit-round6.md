# Adaptive trace promotion in Doom · Round 6 · 19 December 2026

**Adaptive promotion preserved the tick-35 gain over the 32-instruction control and recovered warm DEMO3 performance.** The adaptive JIT took 1.513 s less time on the first playback and 1.978 s less on the third than the current 16-instruction JIT. The tradeoff was a slower interval between ticks 35 and 250 and more total compiler work.

## Standard runs

Medians across three fresh processes per build. The last column compares adaptive elapsed time with the current 16-instruction JIT. Negative values mean less time.

| Workload | Current 16 | Adaptive | Control 32 | QEMU | Change |
| --- | ---: | ---: | ---: | ---: | ---: |
| DEMO3 first playback | 18.569 s | 17.057 s | 17.957 s | 11.324 s | −8.1% |
| DEMO3 second | 13.045 s | 11.177 s | 11.743 s | 11.306 s | −14.3% |
| DEMO3 third | 13.034 s | 11.056 s | 11.762 s | 11.312 s | −15.2% |
| DEMO1 first 35 ticks | 1.880 s | 1.823 s | 1.872 s | 0.139 s | −3.0% |
| DEMO1 warm 35 ticks | 235.3 ms | 234.4 ms | 215.2 ms | 139.0 ms | −0.4% |

Compared with the control, adaptive took 5.0% less time cold and 6.0% less on the third playback of DEMO3. Including guest setup, first-playback time fell from 19.542 s for the current JIT to 18.002 s for adaptive. The shorter DEMO1 results overlap across JIT builds and show little reliable change.

**QEMU still finished the cold playback 5.733 s sooner.** On the third playback adaptive finished 256 ms ahead of QEMU (2.3% less time). The advantage held across these runs, but three processes on one host do not establish a general lead.

| DEMO3 times in series order, seconds | First | Third |
| --- | --- | --- |
| Current 16 | 18.569, 18.674, 18.437 | 13.092, 13.034, 12.638 |
| Adaptive | 17.730, 17.057, 16.840 | 11.088, 11.056, 10.936 |
| Control 32 | 17.603, 17.957, 18.753 | 11.762, 11.769, 11.704 |
| QEMU | 11.383, 11.310, 11.324 | 11.350, 11.312, 11.272 |

On playback three, median CPU time on the emulation thread fell from 12.953 to 11.000 s, with only 1.0% fewer fallback instructions. The median first-minus-third difference within each process rose from 5.640 to 6.001 s. The warm path gained more than the cold path.

## Where the cold run gains and loses time

These medians come from separate instrumented DEMO3 processes. Intervals were calculated within each process before taking medians. Medians need not add to the total.

| DEMO3, seconds | Current 16 | Adaptive | Control 32 | QEMU |
| --- | ---: | ---: | ---: | ---: |
| Through tick 1 | 1.094 | 1.084 | 1.260 | 0.047 |
| Through tick 35 | 2.415 | 2.348 | 2.665 | 0.126 |
| Through tick 250 | 6.309 | 7.259 | 7.359 | 1.815 |
| Tick 35 to 250 only | 3.895 | 4.954 | 4.566 | 1.691 |
| After tick 250 | 12.273 | 10.355 | 11.217 | 9.759 |
| Full instrumented run | 18.381 | 17.679 | 18.551 | 11.559 |

**Early loading held up.** Adaptive reached tick 35 in 2.305–2.358 s compared with 2.031–2.434 s for the current JIT and 2.526–2.793 s for the control. That is 11.9% less median time than the control. The 66 ms advantage over the current median is small relative to the spread of the current runs.

**The tradeoff appears during gameplay.** All three adaptive runs took longer than every current run to reach tick 250, a median penalty of 949 ms. Every adaptive run then finished the remaining work faster than every current run, saving 1.918 s at the median. Fallback instructions through tick 250 actually fell by 10.4%. A smaller fallback count does not guarantee faster execution.

| Median checkpoint-run counter | Current 16 | Adaptive | Control 32 |
| --- | ---: | ---: | ---: |
| Promotions by tick 35 | 16 | 16 | 15 |
| Promotions by tick 250 | 38 | 81 | 44 |
| Promotions by final output | 71 | 276 | 71 |
| Fallback instructions through tick 250 | 1,906,280 | 1,708,014 | 2,100,043 |
| Peak queue depth including setup | 190 | 140 | 275 |
| Successful handoffs | 65.79 M | 46.87 M | 52.59 M |
| Reported worker compilation | 12.575 s | 14.975 s | 14.250 s |
| Process-wide CLR compilation | 15.613 s | 18.062 s | 17.414 s |

The adaptive build spent **19.1% more worker time compiling** and made **28.8% fewer handoffs** than the current build. The extra promotions begin after the earliest checkpoint and coincide with higher mid-run cost. The counters cover all promotions and cannot isolate how much time went to a specific promotion or handoff. Worker time sums truncated milliseconds per completed request, including possible work begun during setup. The CLR timer includes native compilation across the process. Both overlap emulation and each other.

## How the builds differ

* **Current** is the [round 5 JIT](doom-jit-round5.md). It boosts repeatedly missed roots and limits initial Tier 0 hot-root and handoff traces to 16 instructions when at least eight requests are pending on the direct-RAM MC68040 path.
* **Control** is the same JIT with that limit set to 32. Both comparison binaries matched the hashes from round 5.
* **Adaptive** keeps the 16-instruction limit. A trace that filled that budget becomes eligible for a low-priority asynchronous Tier 1 promotion after 4,096 entries, even without internal loops or branch pressure. It waits until fewer than eight requests are pending and retries at most once per 1,024 further entries. Ordinary loop and branch-pressure promotion takes precedence. The installed version stays live until a larger replacement passes the existing generation and MMU checks. Rarely used traces incur no new compilation.

## Reproduction and limits

The [raw results and CPU telemetry](doom-jit-round6.csv) include every attempt. Select `accepted=1` for the 36 accepted processes (144 playbacks). One current-JIT process passed the idle check but reached 54.74% peak host CPU. Its three playbacks were excluded and the full process was rerun.

* Windows x64, Ryzen 5 5600X, affinity `0x44` on logical CPUs 2 and 6, .NET 11 Release, `DOTNET_PROCESSOR_COUNT=2`, one background compiler. QEMU 11.1.0 virt with one TCG vCPU. Engine order rotated across three fresh processes per engine per workload. Each process began after three consecutive two-second windows at or below 5% host CPU. The [harness](../README.md#detecting-contention-on-the-benchmark-cores) rejects whole processes on excess host or sibling load, unrelated work on the benchmark CPUs or excessive time off CPU.
* Standard DEMO3 processes replayed all 2,134 ticks three times. DEMO1 used the separate 35-tick workload, with its first tick in setup. Each of its eight-pass processes contributes the first playback and the median of zero-based passes 3–7 for warm timing. Guest RAM and CPU state reset between passes with compiled code retained. Playback excludes process startup and guest setup. The compiler can carry work over from setup.
* Separate single-playback DEMO3 processes measured checkpoints. The JIT driver read the guest tick word at batch boundaries (up to 2,048 instructions). QEMU used debugger stops around the guest loop at `$02F8A8` and `$02F8B2`, verified each tick through 250 and summed timed continue-to-stop intervals. Extra debugger round trips add overhead. Use the standard series for full-playback comparisons.
* All three JITs shared the same driver within each series. The pinned MC68040 guest binaries and shareware IWAD passed hash checks. All recorded runs matched the reference ticks and 64,000-byte framebuffer hash for their demo. JIT instruction totals matched 2,222,798,848 for DEMO3 and 35,196,928 for DEMO1.

| Binary | SHA-256 |
| --- | --- |
| Adaptive Copper68k.dll | `ddf956f490fcdd91a793fbdd61cb8a03190acced0ebaac46c62192a50abe7d21` |
| 32-instruction control | `8314c51af5911813f9d78b5b53057cb2bddb1d444b411af15f25a07a88450a96` |
| Current Copper68k.dll | `3f48d6a121416687848991449641d79e9384f2189771f827d25d51f6018c76b4` |
| Standard driver | `a2a7b45079cd34b04080c78cd61ad7be705072bfe048a7c799bcb5350ebb542c` |
| Checkpoint driver | `8da665228048f55a1401214fe2b4bd3663d3e60b7f94bd9ccd7d7ff70670a0cd` |
| QEMU | `c53520b74010e112abfdeb845ca6095df167747f38b08f0252b114af06b935c8` |

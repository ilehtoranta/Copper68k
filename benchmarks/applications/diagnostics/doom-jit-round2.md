# Doom JIT follow-up, 17 December 2026

The [previously optimized JIT](README.md#what-changed) is the baseline. Both builds used the working tree based on `764007a9`. The new build includes the four changes suggested by the [second profile](doom-optimized-profile.md). All times are elapsed seconds unless marked otherwise. Speedup is baseline divided by candidate.

## Standard runs

| CPU layout | Workload | Previous JIT | New JIT | Speedup | Musashi | QEMU |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Two physical cores | DEMO1 first | 4.765 | 2.860 | 1.67× | 0.284 | 0.141 |
| Two physical cores | DEMO1 warm | 339.4 ms | 296.3 ms | 1.15× | 282.5 ms | 139.8 ms |
| Two physical cores | DEMO3 fresh | 29.88 | 22.60 | 1.32× | 18.66 | 11.64 |
| Sibling threads | DEMO1 first | 8.040 | 2.883 | 2.79× | 0.297 | 0.225 |
| Sibling threads | DEMO1 warm | 683.9 ms | 552.9 ms | 1.24× | 280.1 ms | 139.3 ms |
| Sibling threads | DEMO3 fresh | 49.21 | 34.72 | 1.42× | 18.19 | 12.03 |

On two cores the new JIT played DEMO3 at **94.4 fps**, up from **71.4 fps**. Musashi reached 114.4 fps and QEMU 183.4 fps. On the website’s sibling-thread layout Copper68k improved from 43.4 to 61.5 fps. Each standard DEMO3 result is one accepted fresh playback. The repeat series below gives a better sense of the spread.

| DEMO3, 2,222,798,848 guest instructions | Previous JIT | New JIT |
| --- | ---: | ---: |
| Two cores, interpreted instructions | 61,299,425 | 4,877,778 |
| Two cores, compiled traces | 4,824 | 3,379 |
| Siblings, interpreted instructions | 59,289,421 | 5,024,690 |
| Siblings, compiled traces | 5,095 | 3,354 |

## Repeated full playback on two cores

Each process ran DEMO3 three times, restoring the guest between playbacks while retaining compiled code. The first new-JIT process was slower than expected, so both JIT builds were tested twice more. The table includes every series that passed the load checks. Musashi and QEMU each ran one three-playback series.

| Process | First | Second | Third |
| --- | ---: | ---: | ---: |
| Previous JIT 1 | 29.64 | 20.90 | 20.32 |
| Previous JIT 2 | 28.70 | 19.63 | 19.18 |
| Previous JIT 3 | 28.96 | 19.59 | 19.35 |
| **Previous JIT median** | **28.96** | **19.63** | **19.35** |
| New JIT 1 | 32.16 | 26.97 | 27.63 |
| New JIT 2 | 21.97 | 15.87 | 15.46 |
| New JIT 3 | 21.16 | 15.64 | 15.36 |
| **New JIT median** | **21.97** | **15.87** | **15.46** |
| Musashi | 18.38 | 18.11 | 18.09 |
| QEMU | 11.48 | 11.33 | 11.44 |

The median third playback improved **1.25×** to **138.1 fps**. This exceeded Musashi’s 117.9 fps in two of the three new-JIT processes. QEMU reached 186.5 fps. Matching QEMU would take another 26% reduction in median elapsed time.

**The warm speedup varied substantially.** The new JIT’s first series regressed 36% on the third playback compared with the first baseline series. It still passed the idle checks and interpreted just 866,778 guest instructions, close to the other two new-JIT series (878,595 and 865,361). The cause of the timing variation is unresolved. The results measure the four changes together and cannot establish how much each change contributed.

## Changes measured together

* Direct-RAM asynchronous compilation waits for 128 sampled hits on an ordinary root. Repeated requests raise its pending priority in bounded increments. Handoff and promotion requests retain their own thresholds.
* The 040 V2 JIT handles register-source wide long multiply and long divide, LINK.W and UNLK. Long divide shares the arithmetic and exception helper with the interpreter. Direct full-format indexed MOVE supports null, word and long base displacements, with or without a base register. Memory indirection and suppressed indexes stay on the existing fallback path.
* Aligned MOVEM.L predecrement saves and postincrement restores can transfer a validated direct RAM range by visiting only registers in the mask. Other accesses retain the original checked paths.
* Generated code omits redundant operand masks and flag inputs. It moves secondary memory probes out of the direct RAM path and uses a larger compiled handoff cache with a different index calculation.

## Method

The [run data](doom-jit-round2.csv) use the [application protocol](../README.md#engine-comparison) on a Ryzen 5 5600X with Windows x64, .NET 11 Release, `DOTNET_PROCESSOR_COUNT=2` and an emulated 68040. Affinity `0x500` spans two physical cores. `0xC00` selects sibling threads of one core. All engines used the same pinned `-m68040` PureDOOM binaries and shareware IWAD. Musashi used commit `313ebf1` rebuilt with Zig 0.14.1 at `-O3`. QEMU used the [pinned 11.1.0 binary](../results/1.5.36/engines.json) with TCG on the virt machine. QEMU timing includes the debugger continue-to-stop round trip.

DEMO1 covers 35 ticks in eight passes. Warm means the median of zero-based passes 3–7. DEMO3 covers all 2,134 ticks, including level loading. Setup, readback and hashing are outside the timer. The CSV separates standalone processes (`passes=1`) from three-playback processes (`passes=3`) and short runs (`passes=8`). The process start time and load measurements are repeated on each row in that process.

Only runs with three consecutive two-second preflight windows at or below 5% CPU, mean load at or below 25% and peak load at or below 45% are included. The regression test process was paused during both measurement blocks and resumed after each. One additional replay process exceeded the peak limit and was repeated. Each of the 96 accepted passes matched the expected tick range and 64,000-byte final framebuffer SHA-256. These checks cover final output. No conclusions about hardware cycle accuracy follow from the benchmark.

The Release CPU suite passed 7,544 tests with 109 skipped and no failures. The 174 focused JIT and MOVEM tests and the 11 benchmark validation tests passed.

| File | SHA-256 |
| --- | --- |
| Previous Copper68k.dll | `f215f21d44cd8103a1637f62ee314dd8ce448600a8572d1d5678c28b41bb7c42` |
| New Copper68k.dll | `8f4b509dda341962f7d72df9eaa07509fd86e76f5a33fbfd9ea171f60b1f96e4` |
| Shared benchmark driver | `7bdc43247d4d73c64498f1f7fd7dd8d1a5d9b5083778ee2a0bc52435e00e3317` |
| Musashi runner | `eb7150f29f90032286f2046754582526eb55e7ae75feed882a15c92c5b106ebe` |

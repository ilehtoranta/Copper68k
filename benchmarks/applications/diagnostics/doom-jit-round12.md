# Doom initial trace sizing · Round 12 · 20 December 2026

**The refinement reduced full-playback compilation work in all nine series against both JITs.** Between ticks 35 and 250 it reduced median worker time by 17.2% against the round 9 baseline and 10.3% against [round 11 sizing alone](doom-jit-round11.md). Paired results in that interval were much closer against sizing alone. The full cold elapsed-time advantage was inconsistent, and warm DEMO3 medians rose slightly.

[Raw measurements including rejected attempts](doom-jit-round12.csv)

## What changed

The direct asynchronous compiler keeps the existing queue order and promotion thresholds. At dispatch, an initial hot root with other work waiting uses the ordinary 32-instruction Tier 0 limit unless demand recurred. This avoids speculative expansion to 64 instructions. A renewed request can still expand, even if the second visit arrived before another admission. A root selected with the queue otherwise empty retains its original budget.

The 16-instruction cap remains for requests admitted under pressure and for stale hot roots or handoffs at dispatch (at least eight requests including the selected one, 16 further admissions without renewed demand). Existing adaptive promotion remains available for capped traces. No guest tick or Doom address controls the policy.

## Cold compilation

Medians from separate single-playback DEMO3 processes. Differences between checkpoints were calculated within each process before taking medians. Times in seconds.

| Measure | Current JIT | Sizing only | Refined | QEMU 11.1.0 |
| --- | ---: | ---: | ---: | ---: |
| First tick | 1.098 | 1.037 | 1.051 | 0.047 |
| Tick 35 | 2.411 | 2.346 | 2.394 | 0.125 |
| Tick 250 | 7.293 | 6.862 | 6.531 | 1.805 |
| Elapsed ticks 35–250 | 4.878 | 4.504 | 4.108 | 1.679 |
| Worker compilation ticks 35–250 | 4.228 | 3.904 | 3.502 | — |
| CLR compilation ticks 35–250 | 5.006 | 4.604 | 4.713 | — |
| Installed promotions ticks 35–250 | 75 | 53 | 50 | — |
| Fallback instructions ticks 35–250 | 544,448 | 565,769 | 566,874 | — |
| Full worker compilation | 14.753 | 14.412 | 13.799 | — |
| Full CLR compilation | 17.734 | 17.547 | 16.820 | — |
| Expanded graphs | 751 | 703 | 469 | — |
| Installed promotions | 280 | 281 | 284 | — |

The refined build expanded 37.5% fewer graphs than the baseline and 33.3% fewer than sizing alone. Full worker compilation fell 6.5% and 4.3% respectively, and full CLR compilation fell 5.2% and 4.1%. The worker counter sums truncated milliseconds for completed requests. The CLR timer includes native compilation across the process. Both overlap emulation and one another.

**The early gain is clearest against the current JIT.** In ticks 35–250 the refinement won seven of nine elapsed-time and worker-time comparisons against the baseline. Against sizing alone it won four elapsed-time comparisons and five worker-time comparisons. The median paired worker saving was just 7 ms against sizing alone. Process-wide CLR time in that interval was 2.4% higher by separate medians, despite a 24 ms median paired saving. The data support less total compilation, with a less certain incremental benefit in this specific interval.

| Median paired change, refined minus comparator | Current JIT | Sizing only |
| --- | ---: | ---: |
| Elapsed ticks 35–250 | −408 ms | +3 ms |
| Worker ticks 35–250 | −409 ms | −7 ms |
| CLR ticks 35–250 | −642 ms | −24 ms |
| Standard cold DEMO3 | +240 ms | −72 ms |
| Third playback | +143 ms | +71 ms |

## Standard playback

Independent processes without checkpoint instrumentation. Median seconds, lower is better.

| Workload | Current JIT | Sizing only | Refined | QEMU |
| --- | ---: | ---: | ---: | ---: |
| DEMO3 first playback | 17.906 | 17.673 | 17.225 | 11.391 |
| Second playback | 11.187 | 11.161 | 11.194 | 11.366 |
| Third playback | 11.104 | 11.116 | 11.148 | 11.386 |
| DEMO1 first 35 ticks | 1.879 | 1.818 | 1.759 | 0.144 |
| DEMO1 warm 35 ticks | 0.254 | 0.248 | 0.231 | 0.138 |

Separate medians show 3.8% less cold DEMO3 time than the baseline and 2.5% less than sizing alone. The refined build won only four of nine pairs against the baseline and six against sizing alone. Warm DEMO3 medians rose 0.1–0.4% versus the baseline. Short cold DEMO1 beat the baseline in all nine series. QEMU completed cold DEMO3 5.834 s sooner than the refined build and took 238 ms longer on the third playback.

| Series | Cold current / sizing / refined | Ticks 35–250 current / sizing / refined |
| --- | ---: | ---: |
| 1 | 17.927 / 18.160 / 16.969 | 4.571 / 4.912 / 3.192 |
| 2 | 17.076 / 17.907 / 18.004 | 4.927 / 4.516 / 4.519 |
| 3 | 18.322 / 17.789 / 17.106 | 5.130 / 4.910 / 4.823 |
| 4 | 16.916 / 17.673 / 17.156 | 5.557 / 4.383 / 4.704 |
| 5 | 18.191 / 17.297 / 17.225 | 4.878 / 4.177 / 4.958 |
| 6 | 18.858 / 16.986 / 16.930 | 4.810 / 4.504 / 4.044 |
| 7 | 17.118 / 16.587 / 17.397 | 3.760 / 3.213 / 3.910 |
| 8 | 17.906 / 17.159 / 18.515 | 3.808 / 3.400 / 3.758 |
| 9 | 17.096 / 18.282 / 17.960 | 5.107 / 4.756 / 4.108 |

## Method and validation

Windows x64, Ryzen 5 5600X, affinity `0x44`, .NET 11 Release, two processors available to .NET, one JIT worker. Nine series rotated the three JITs, reversing order in the middle three. QEMU ran in series 1, 5 and 9. Each process waited for three consecutive two-second windows at or below 5% CPU. The [contention checks](../README.md#detecting-contention-on-the-benchmark-cores) rejected 26 attempts (99 rows). All 360 accepted playbacks across 90 processes matched expected output sizes, hashes and tick boundaries. JIT instruction totals matched 2,222,798,848 for DEMO3 and 35,196,928 for DEMO1. Collection spanned several hours and host conditions varied.

Standard DEMO3 used three full passes with guest resets and compiled code retained. Warm DEMO1 uses each process's median of zero-based passes 3–7. Timings exclude guest setup. Checkpoints use JIT batch boundaries or timed QEMU debugger continues through the guest loop. QEMU includes debugger and system overhead.

The [round 11](doom-jit-round11.md) baseline, sizing-only DLL, standard and checkpoint drivers and QEMU hashes were reproduced. Refined DLL SHA-256 was `7571a555ca1c3e1b7e9f744eefca26e1886a98e1ec0338e6b1c26f2dd5d15641`. The refined non-synthetic suite passed 6,481 tests with 19 skips. All 14 results-harness tests passed.

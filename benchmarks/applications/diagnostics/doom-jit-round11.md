# Doom scheduling and trace sizing in isolation · Round 11 · 19–20 December 2026

**Demand-based scheduling is the strongest explanation for the full cold regression.** Adding it slowed six of eight cold DEMO3 pairs with the original sizing policy and six of eight with the new sizing policy. Both changes independently slowed progress to tick 250. The [round 10](doom-jit-round10.md) third-playback regression did not reproduce.

[Validated runs and rejected attempts](doom-jit-round11.csv) · [Scheduling patch](doom-jit-round11-schedule.patch) · [Sizing patch](doom-jit-round11-size.patch) · [Combined patch](doom-jit-round10.patch)

## Standard playback

Median seconds across eight series per JIT and three for QEMU. Lower is better. The baseline is the local [round 9 JIT](doom-jit-round9.md). All engines were rerun.

| Workload | Baseline | Scheduling | Sizing | Both | QEMU 11.1.0 |
| --- | ---: | ---: | ---: | ---: | ---: |
| DEMO3 cold | 17.495 | 17.888 | **17.199** | 17.861 | 11.448 |
| Second playback | 11.157 | 11.238 | 11.209 | 11.082 | 11.391 |
| Third playback | 11.169 | 11.120 | 11.001 | 11.008 | 11.367 |
| DEMO1 first 35 ticks | 1.901 | 1.773 | 1.797 | 1.735 | 0.141 |
| DEMO1 warm 35 ticks | 0.242 | 0.219 | 0.226 | 0.237 | 0.137 |

Sizing alone saved 296 ms (1.7%) on median full cold playback, winning five of eight pairs. On pass two it took 0.5% longer and lost seven pairs. On pass three it took 1.5% less time and won five pairs. The combined build took 2.1% longer cold and 1.4% less time on pass three. QEMU finished cold playback 5.751 s sooner than sizing alone. The sizing build finished pass three 366 ms sooner than QEMU.

## Isolating the changes

The table gives the median of within-series differences in milliseconds. Positive means the added change took longer. These paired estimates differ from subtraction of independent medians.

| Added change | Cold DEMO3 | Cold wins | Pass 2 | Pass 3 | Tick 250 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Scheduling over baseline | +703 | 2/8 | +17 | −21 | +1,116 |
| Scheduling over sizing | +608 | 2/8 | −90 | +27 | +124 |
| Sizing over baseline | −414 | 5/8 | +39 | −34 | +409 |
| Sizing over scheduling | +37 | 4/8 | −98 | +14 | −40 |

Averaging the two scheduling differences within each series, then taking the median, gives **+478 ms cold**. Seven series showed a scheduling penalty on that measure. The analogous sizing estimate was −449 ms, with five series favoring sizing. The effects varied substantially. These estimates describe this workload and host.

| Cold DEMO3 series | Baseline | Scheduling | Sizing | Both |
| --- | ---: | ---: | ---: | ---: |
| 1 | 16.964 | 18.625 | 16.401 | 17.514 |
| 2 | 17.703 | 16.856 | 17.787 | 18.372 |
| 3 | 17.612 | 18.546 | 16.533 | 16.895 |
| 4 | 17.378 | 19.156 | 17.112 | 18.204 |
| 5 | 17.946 | 17.958 | 17.285 | 17.917 |
| 6 | 16.251 | 17.586 | 18.242 | 17.762 |
| 7 | 17.217 | 17.690 | 17.911 | 17.806 |
| 8 | 18.518 | 17.818 | 16.743 | 18.500 |

## Cold compilation

Separate single-playback processes measured progress and compiler activity.

| Median | Baseline | Scheduling | Sizing | Both | QEMU |
| --- | ---: | ---: | ---: | ---: | ---: |
| First tick, s | 1.119 | 1.043 | 1.037 | 1.044 | 0.048 |
| Tick 35, s | 2.474 | 2.389 | 2.351 | 2.351 | 0.127 |
| Tick 250, s | 6.123 | 7.243 | 6.659 | 6.858 | 1.816 |
| Elapsed ticks 35–250, s | 3.612 | 4.782 | 4.289 | 4.546 | 1.689 |
| Worker compilation ticks 35–250, s | 3.076 | 4.162 | 3.692 | 3.927 | — |
| CLR compilation ticks 35–250, s | 4.142 | 5.189 | 4.697 | 4.782 | — |
| Promotions through tick 250 | 39 | 87.5 | 57 | 79.5 | — |
| Full worker compilation, s | 14.457 | 14.974 | 14.378 | 14.547 | — |
| Full CLR compilation, s | 17.463 | 17.846 | 17.439 | 17.554 | — |

Scheduling alone reached tick 35 3.4% sooner but tick 250 18.3% later. During that interval the worker spent 35.3% more time compiling and installed 14.4% more traces, even as fallback instructions fell 24.7%. Sizing alone reached tick 35 5.0% sooner and tick 250 8.7% later. Each alternative lost six of eight tick-250 comparisons. The counters suggest compiler work moved earlier. They cannot establish which individual promotions caused the slowdown.

**Recommendation.** Keep round 9 as the default. Sizing alone deserves a follow-up that protects the interval from ticks 35 to 250. Avoid applying the scheduling change across all initial roots. Short DEMO1 behaves differently, with scheduling alone winning all eight warm comparisons.

## Reproduction and limits

* Apply one of the linked patches to the round 9 tree at a time. Scheduling alone ages stale initial requests after 16 admissions when at least eight requests are pending, preserving the original sizing rules. Sizing alone preserves queue order and checks the same age and backlog at dispatch to shorten stale hot roots and handoffs to 16 instructions and disable speculative expansion. The combined build uses the original round 10 priority demotion as the marker for shortening. Because reordering changes which requests become stale, the affected traces can differ between variants. Both isolated builds share demand tracking. Each experimental build passed 169 focused tests.
* Windows x64, Ryzen 5 5600X, affinity `0x44`, .NET 11 Release, two logical CPUs available to .NET, one JIT compiler worker. The four JITs rotated through a balanced four-order design twice for each workload. QEMU was interleaved in the first three series. Runs spanned several hours, so host conditions may still contribute to variation.
* Every process waited for three consecutive two-second windows at or below 5% CPU. The [contention checks](../README.md#detecting-contention-on-the-benchmark-cores) rejected 36 attempts (107 rows marked `accepted=0`). All 420 accepted playbacks across 105 processes matched expected output hashes, sizes and ticks. JIT instruction totals matched 2,222,798,848 for DEMO3 and 35,196,928 for DEMO1.
* Standard DEMO3 uses three passes with guest resets and compiled code retained. Warm DEMO1 uses the median of zero-based passes 3–7 per process. Playback excludes setup. Checkpoints use JIT batch boundaries or timed QEMU debugger continues around the guest loop. QEMU includes debugger and system overhead. Worker time sums completed jobs in truncated milliseconds. CLR compilation is process-wide. Both overlap guest execution.
* The baseline, combined build, both benchmark drivers and QEMU matched the [round 10 hashes](doom-jit-round10.md). Scheduling-only SHA-256 was `775db953f1e76a9e7ab34835eb412848444aa4c3761a6fb8cdc8d5b14a16b68f`. Sizing-only SHA-256 was `0265a93512640c7969d37868e0ce11f2a174d37f32d275d6dd1459019aea7a7e`.

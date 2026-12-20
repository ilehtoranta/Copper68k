# Sharing scalar fault exits in Doom · Round 7 · 19 December 2026

**Keep the [adaptive JIT](doom-jit-round6.md).** Sharing a single fault exit across scalar memory accesses accelerated early gameplay but slowed every warm DEMO3 run. Limiting the change to initial traces recovered most of the warm loss and gave up most of the early gain.

## What changed

The MC68040 V2 bus emitter in `9727ad2` generates an exception region and guest state writeback for each faultable scalar access. The experiment moved the catch into reusable read and write helpers on the slow path. Each returned an optional MMU fault. A branch to a common exit in the generated trace recorded the completed instruction count, stored guest state once and rethrew the fault with its original stack. The second version used this only for Tier 0 and kept inline exception regions for promoted traces. Both experiments were removed. The read and write fault regression cases remain.

## Elapsed time

Medians in seconds across three processes per cell. The [raw CSV](doom-jit-round7.csv) calls the builds `baseline`, `candidate` and `tier`, respectively.

| Workload | 9727ad2 | Shared at all tiers | Shared at Tier 0 |
| --- | ---: | ---: | ---: |
| DEMO3 through tick 1 | 1.050 | 1.086 | 1.112 |
| Through tick 35 | 2.372 | 2.427 | 2.339 |
| Through tick 250 | 7.538 | 6.288 | 7.284 |
| Tick 35 to 250 | 5.166 | 3.851 | 4.945 |
| DEMO3 first playback | 17.693 | 18.402 | 17.525 |
| Guest setup plus first playback | 18.639 | 19.356 | 18.472 |
| Second playback | 11.013 | 11.977 | 11.108 |
| Third playback | 10.917 | 11.876 | 10.999 |
| DEMO1 first 35 ticks | 1.842 | 1.856 | 1.879 |
| DEMO1 warm 35 ticks | 0.228 | 0.233 | 0.256 |

Between ticks 35 and 250, sharing at all tiers reduced elapsed time by 25.5% and process-wide CLR compilation time by 26.7% (5.355 to 3.924 s). Fewer traces were installed in that interval (1,213 to 1,126) and fallback instructions rose 9.5%. Across the full playback, CLR compilation time barely changed (17.709 to 17.700 s). Compilation overlaps execution. These counters cannot isolate the cost of a single generated trace.

The Tier 0 version's 1.0% cold reduction falls inside the baseline spread of 16.299–18.301 s. Third playback times were consistently higher (10.988–11.038 s versus 10.912–10.929 s). DEMO1 warm medians varied substantially. The next useful measurement is CLR compilation time by tier and trace root, especially for promotions before tick 250.

## Method

Windows x64, Ryzen 5 5600X, .NET 11 Release, affinity `0x44`, two logical processors available to .NET and one compiler worker. Baseline and all-tier builds alternated order. The Tier 0 follow-up ran afterward, so small differences may reflect run order. Each process waited for three consecutive two-second windows at or below 5% CPU. The [contention checks](../README.md#detecting-contention-on-the-benchmark-cores) rejected one three-pass run, retained as `accepted=0`. All 108 accepted playbacks matched expected output, tick counts and instruction counts.

Separate single-playback DEMO3 processes recorded cumulative checkpoints. Interval differences were computed within each process before taking medians. Standard processes replayed DEMO3 three times or the 35-tick DEMO1 workload eight times with guest state reset and compiled code retained. Warm DEMO1 uses each process's median of zero-based passes 3–7. Playback excludes setup unless indicated.

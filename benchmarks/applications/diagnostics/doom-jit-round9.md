# Doom promotion checks and deduplication · Round 9 · 19 December 2026

**Full cold DEMO3 took 298 ms less at the median.** The new JIT finished first in five of seven cold pairs. Full warm medians changed by about 0.1% each way. Short warm DEMO1 took 7 ms longer, and tick 250 showed no consistent improvement. [Raw runs, including rejected processes](doom-jit-round9.csv).

## Standard playback

Seconds, lower is better. Change compares the new median with the [9727ad2 baseline](doom-jit-round8.md). Seven fresh processes per JIT and three for QEMU per workload.

| Workload | 9727ad2 | New | QEMU 11.1.0 | Change |
| --- | ---: | ---: | ---: | ---: |
| DEMO3 first playback | 16.957 | 16.659 | 11.524 | −1.8% |
| Second playback | 11.281 | 11.293 | 11.637 | +0.1% |
| Third playback | 11.206 | 11.194 | 11.533 | −0.1% |
| DEMO1 first 35 ticks | 1.774 | 1.499 | 0.140 | −15.5% |
| DEMO1 warm 35 ticks | 0.253 | 0.260 | 0.138 | +2.8% |

QEMU finished cold DEMO3 5.135 s sooner. The new JIT finished the third pass 339 ms sooner than QEMU. With guest setup included, first DEMO3 playback fell from 17.938 to 17.646 s. The median within-process first-minus-third gap fell from 5.738 to 5.416 s. That gap also includes changes in fallback and dispatch.

Short DEMO1 won six of seven cold pairs and lost five of seven warm pairs. The median sum of eight playback times fell from 4.114 to 3.692 s. Short replays still see background compilation. These data do not establish warm parity on every workload.

## Cold checkpoints and compiler work

Separate single-playback DEMO3 processes measured guest progress. Time in seconds.

| Checkpoint | 9727ad2 | New | QEMU | Change |
| --- | ---: | ---: | ---: | ---: |
| First tick | 1.228 | 1.168 | 0.048 | −4.9% |
| Tick 35 | 2.462 | 2.488 | 0.126 | +1.1% |
| Tick 250 | 6.152 | 6.544 | 1.808 | +6.4% |
| Tick 35 to 250 | 3.552 | 4.096 | 1.682 | +15.3% |
| After tick 250 | 10.860 | 10.690 | 9.939 | −1.6% |

| Series | Tick 250 baseline / new | Promotions by 250 baseline / new | Standard cold baseline / new | Standard third baseline / new |
| --- | ---: | ---: | ---: | ---: |
| 1 | 8.095 / 7.642 | 111 / 106 | 17.399 / 16.867 | 11.373 / 11.390 |
| 2 | 6.152 / 7.560 | 38 / 98 | 17.831 / 18.329 | 11.035 / 10.931 |
| 3 | 6.171 / 6.771 | 38 / 46 | 16.723 / 16.514 | 11.199 / 11.123 |
| 4 | 5.573 / 5.449 | 34 / 37 | 16.511 / 16.609 | 11.068 / 11.194 |
| 5 | 5.394 / 5.571 | 36 / 36 | 17.236 / 16.793 | 11.278 / 11.111 |
| 6 | 6.594 / 6.544 | 34 / 43 | 16.944 / 16.659 | 11.206 / 11.264 |
| 7 | 5.887 / 5.602 | 38 / 36 | 16.957 / 16.628 | 11.842 / 11.276 |

The new JIT reached tick 250 sooner in four pairs, with a median paired saving of 51 ms. Comparing the medians of the two distributions gives a 391 ms slowdown. The largest loss was series 2, with 60 more promotions by tick 250. From ticks 35 to 250 median installations rose from 978 to 1,114 and fallback instructions fell from 794,061 to 646,910. The timing varies with when compiler work occurs. These counters cannot establish causation.

| Checkpoint process metric | 9727ad2 | New |
| --- | ---: | ---: |
| Worker compilation through tick 250 | 5.283 s | 5.564 s |
| CLR compilation through tick 250 | 6.921 s | 7.541 s |
| Full worker compilation | 14.471 s | 14.309 s |
| Full CLR compilation | 18.354 s | 18.087 s |
| Enqueued requests | 3,475 | 3,421 |
| Installed promotions | 280 | 283 |
| Confirmed pre-emission skips including setup | unavailable | 60 |

Both full compilation counters fell in six pairs. Worker time sums truncated milliseconds for completed requests. CLR time covers process-wide native compilation. Both overlap emulation. Unlike the [per-trace profile](doom-jit-round8.md), these are aggregate diagnostics. The next experiment should test recent demand before expanding initial traces under backlog, retaining the existing eligibility of frequently used renderer traces.

## Implementation and validation

The worker compares the decoded graph with the source version before generating a delegate. A non-expanding plan returns to the emulation owner for the usual generation, MMU and version checks before blocking the requested tier. Branch-pressure promotions that can advance further remain eligible. Fusion has a separate key. Equivalent non-pressure requests share the same source version and collection tier, with a reservation held until the owner drains the completed result.

Windows x64, Ryzen 5 5600X, affinity `0x44`, .NET 11 Release, two processors available to .NET, one JIT worker. Three initial series rotated all engines. Four additional alternating JIT pairs followed mixed checkpoint results. Each process waited for three consecutive two-second windows at or below 5% CPU. The [contention checks](../README.md#detecting-contention-on-the-benchmark-cores) rejected ten processes (32 rows marked `accepted=0`). All 204 accepted playbacks matched output size, SHA-256 and tick boundaries. JIT instruction totals matched 2,222,798,848 for DEMO3 and 35,196,928 for DEMO1.

The [round 6 procedure](doom-jit-round6.md) uses three full DEMO3 passes with guest state reset and compiled code retained. Warm DEMO1 is the median of zero-based passes 3–7 within each process, then across processes. Checkpoints use JIT batch boundaries or QEMU debugger stops around the guest loop, verifying each tick through 250. Debugger overhead and system emulation affect QEMU. Standard timings exclude guest setup and checkpoint instrumentation.

| Binary | SHA-256 |
| --- | --- |
| Baseline | `ddf956f490fcdd91a793fbdd61cb8a03190acced0ebaac46c62192a50abe7d21` |
| New JIT | `11b1cf7f0f733c58021193d74ac477e637e7fabb086cfec3b406a31af1ba8803` |
| Standard driver | `7160cdcc9848ea698a3b1a12f2781a575f41c996b38884018fb416b9548d9e7a` |
| Checkpoint driver | `4790df5ca95dc0bc04302f03af6a4b597f3ef9154158e2e3a9b25a4f807bab41` |
| QEMU | `c53520b74010e112abfdeb845ca6095df167747f38b08f0252b114af06b935c8` |

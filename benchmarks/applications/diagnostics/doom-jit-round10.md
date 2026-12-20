# Recent demand and speculative trace expansion in Doom · Round 10 · 19 December 2026

**Keep the [round 9 JIT](doom-jit-round9.md).** The combined queue changes reached tick 35 sooner but took 472 ms longer for full cold DEMO3 and 267 ms longer for the third playback. They lost six of seven pairs on each measure. The [tested implementation and regression test](doom-jit-round10.patch) are preserved separately. The production code was restored and its DLL matched the starting SHA-256.

## Playback results

Medians in seconds across seven fresh processes for each JIT and three for QEMU. Change compares the candidate with the baseline. The last column counts pairs with less elapsed time for the candidate.

| Standard workload | Round 9 | Candidate | QEMU 11.1.0 | Change | Wins |
| --- | ---: | ---: | ---: | ---: | ---: |
| DEMO3 first playback | 16.392 | 16.865 | 11.600 | +2.9% | 1/7 |
| Second playback | 11.242 | 11.164 | 11.385 | −0.7% | 5/7 |
| Third playback | 10.983 | 11.250 | 11.439 | +2.4% | 1/7 |
| DEMO1 first 35 ticks | 1.845 | 1.749 | 0.139 | −5.2% | 5/7 |
| DEMO1 warm 35 ticks | 0.231 | 0.236 | 0.139 | +2.3% | 4/7 |

Including guest setup, cold DEMO3 rose from 17.458 to 17.849 s. The median within-pair changes were +334 ms cold and +290 ms on pass three. DEMO1 warm results were mixed. The candidate had a slightly higher median despite winning four pairs.

| Series | Cold baseline / candidate | Third baseline / candidate | Tick 250 baseline / candidate |
| --- | ---: | ---: | ---: |
| 1 | 16.392 / 17.264 | 10.928 / 11.107 | 5.907 / 6.191 |
| 2 | 16.833 / 16.865 | 11.360 / 11.098 | 5.649 / 6.157 |
| 3 | 16.126 / 16.646 | 10.960 / 11.250 | 6.356 / 5.649 |
| 4 | 17.452 / 17.141 | 11.826 / 12.424 | 5.522 / 5.803 |
| 5 | 16.339 / 16.673 | 10.983 / 11.296 | 5.568 / 6.413 |
| 6 | 16.247 / 16.498 | 10.893 / 11.250 | 5.615 / 5.929 |
| 7 | 16.619 / 17.072 | 10.987 / 11.063 | 6.241 / 5.807 |

## Compilation and early gameplay

Separate checkpoint processes measured a single cold DEMO3 playback. Worker time sums completed jobs in truncated milliseconds. CLR compilation time covers the process. Both overlap emulation.

| Checkpoint | Round 9 | Candidate | QEMU | Change |
| --- | ---: | ---: | ---: | ---: |
| First tick | 1.124 s | 1.063 s | 0.047 s | −5.4% |
| Tick 35 | 2.487 s | 2.410 s | 0.125 s | −3.1% |
| Tick 250 | 5.649 s | 5.929 s | 1.804 s | +5.0% |
| Ticks 35–250 | 3.370 s | 3.560 s | 1.678 s | +5.6% |
| Worker time through tick 250 | 4.827 s | 5.028 s | — | +4.2% |
| CLR time through tick 250 | 6.209 s | 6.712 s | — | +8.1% |
| Full worker time | 14.352 s | 14.235 s | — | −0.8% |
| Full CLR time | 18.233 s | 18.257 s | — | +0.1% |

Median peak queue depth fell from 370 to 225. Between ticks 35 and 250 installations rose from 876 to 986, fallback instructions fell 33.8%, and CLR compilation rose 16.6%. Both JITs had 39 promotions at tick 250. Across the playback, expanded graphs increased from 600 to 626 even as total requests fell from 3,495 to 3,400. A smaller backlog can allow more newly admitted requests to qualify for expansion. Aggregate counters cannot establish which change caused the regression. A useful follow-up would test demand aging alone with the original trace sizing policy.

## Experiment and validation

The direct asynchronous queue tracked the most recent admission sequence for pending roots. With at least eight requests, initial hot roots, handoff targets and graph holes with no renewed demand for 16 further admissions dropped to the lowest priority, preserving FIFO ties. Renewed demand could raise priority again. At dispatch, still-stale deferred hot roots and handoffs used the 16-instruction initial budget without speculative expansion. Adaptive promotion remained available. The [patch](doom-jit-round10.patch) applies to the round 9 source with `git apply benchmarks/applications/diagnostics/doom-jit-round10.patch` from the repository root.

[Raw measurements](doom-jit-round10.csv) include all 51 accepted processes and 16 rejected attempts. The [contention checks](../README.md#detecting-contention-on-the-benchmark-cores) required three consecutive two-second windows at or below 5% CPU before launch. The first three series rotated all engines. Four more alternated the JITs after the host became idle again. All 204 accepted playbacks matched expected output hashes, sizes and ticks. Both JITs executed 2,222,798,848 guest instructions for DEMO3 and 35,196,928 for DEMO1.

Windows x64, Ryzen 5 5600X, affinity `0x44`, .NET 11 Release, two logical CPUs available to .NET and one compiler worker. Standard DEMO3 uses three full passes with guest resets and compiled code retained. Warm DEMO1 uses each process's median of zero-based passes 3–7. Checkpoints use JIT batch boundaries or timed QEMU debugger continues through the guest loop. QEMU includes debugger and system emulation overhead. All comparisons use fresh measurements.

| Binary | SHA-256 |
| --- | --- |
| Round 9 | `11b1cf7f0f733c58021193d74ac477e637e7fabb086cfec3b406a31af1ba8803` |
| Candidate | `e51a0d65a5608de4d0080cb40cfd2e3c926e8a0bc80e681cb43f0fcf787ba618` |
| Standard driver | `167a14c15be90c47e140a12d1d4165102e96856e48aff2ae72fdfee94680ccdf` |
| Checkpoint driver | `c13e1bba6afa3c70d6fcf5c96e65baac24343d5446c37c4a97a167a5eac876c0` |
| QEMU | `c53520b74010e112abfdeb845ca6095df167747f38b08f0252b114af06b935c8` |

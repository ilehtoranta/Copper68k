# Doom JIT comparison against 1.5.36

The [round 12 sizing refinement](doom-jit-round12.md) reduced total worker and CLR compilation in all nine series against both previous builds. Tick 35–250 worker time fell 17.2% against round 9. The full cold playback result varied across pairs.

The [round 11 isolation test](doom-jit-round11.md) found that adding scheduling slowed cold DEMO3 in six of eight pairs under each sizing policy. Sizing alone improved full cold time by 1.7% but took 8.7% longer to reach tick 250.

The [round 10 queue experiment](doom-jit-round10.md) reached tick 35 sooner but slowed full cold DEMO3 by 2.9% and the third playback by 2.4%. The round 9 implementation remains in use.

The [round 9 promotion comparison](doom-jit-round9.md) measured 1.8% less time for full cold DEMO3, similar warm DEMO3 times and 2.8% more time for warm DEMO1. Tick 250 varied across seven JIT pairs.

The [round 8 native compilation profile](doom-jit-round8.md) attributes 87.8% of compiler time before tick 250 to Tier 0. It identifies promotions rejected after native compilation and measures use of individual versions across three playbacks.

The [round 7 fault handling experiment](doom-jit-round7.md) cut time through tick 250 by 16.6% but slowed warm DEMO3 by 8.8%. The adaptive JIT remains unchanged.

The [round 6 adaptive promotion comparison](doom-jit-round6.md) measured 8.1% less time on cold DEMO3 and 15.2% less on the third playback than round 5. It compares all three JIT builds and QEMU, including the slowdown between ticks 35 and 250.

The [round 5 Doom comparison](doom-jit-round5.md) found an 11.2% improvement through tick 35 but 7.4% more time for cold DEMO3 and 11.2% more for the third playback. A separate control tested the effect of restoring the 32-instruction trace limit under backlog.

The [round 4 cold-start profile](doom-round4-profile.md) explains the 2.2% full-playback result, separates startup from the rest of DEMO3 and tracks native compilation, queued rendering work and trace reuse.

The [round 4 JIT comparison](doom-jit-round4.md) measured 19.1% less time to tick 35 of DEMO3 and 2.2% less time for a full cold playback. Warm DEMO3 stayed close to QEMU.

The [round 3 cold-start profile](doom-round3-profile.md) compares the first 35 ticks of DEMO3 with QEMU and measures native compilation time, queue delays and how often compiled traces run.

The [third round of JIT changes](doom-jit-round3.md) improved full DEMO3 throughput by 1.20× on first playback and 1.38× on third playback. The comparison includes QEMU, per-core contention checks and rejected series.

The [round 2 Doom profile against QEMU](doom-round2-profile.md) tests direct RAM coverage and reproduces the warm replay slowdown with controlled CPU contention.

The [follow-up profile](doom-optimized-profile.md) compares the optimized JIT with Musashi and QEMU on fresh and repeated Doom playbacks.

The [next round of JIT changes](doom-jit-round2.md) improved fresh DEMO3 by 1.32× on two physical cores and 1.42× on sibling threads. The report includes all three warm replay series and the observed slowdown in one of them.

The optimized JIT ran the full `-m68040` demo **1.99× faster with the published affinity** and **2.06× faster on two physical cores**. These are fresh comparisons against the NuGet release, using the same affinity within each row.

## Idle results, 17 December 2026

| Guest target | Physical cores | Workload | 1.5.36 | Candidate | Speedup |
| --- | ---: | --- | ---: | ---: | ---: |
| `-m68040` | 1 | DEMO1 first pass | 10.587 s | 7.485 s | 1.41× |
| `-m68040` | 1 | DEMO1 warm | 1,267.5 ms | 655.3 ms | 1.93× |
| `-m68040` | 1 | DEMO3 | 97.892 s | 49.241 s | 1.99× |
| `-m68040` | 2 | DEMO1 first pass | 5.855 s | 4.785 s | 1.22× |
| `-m68040` | 2 | DEMO1 warm | 673.6 ms | 320.0 ms | 2.11× |
| `-m68040` | 2 | DEMO3 | 60.238 s | 29.187 s | 2.06× |
| `-m68000` | 2 | DEMO1 first pass | 6.083 s | 4.525 s | 1.34× |
| `-m68000` | 2 | DEMO1 warm | 576.7 ms | 323.3 ms | 1.78× |
| `-m68000` | 2 | DEMO3 | 57.385 s | 32.400 s | 1.77× |

With the published mask `0xC00` (two sibling threads), DEMO3 rose from **21.80 to 43.34 fps**. Out of 2,222,798,848 guest instructions, interpreter fallbacks fell from 162,019,061 to 57,024,099 (−64.8%). Switching both builds to mask `0x500` (one thread on each of two physical cores) yielded **35.43 to 73.11 fps**. The second compiler target uses the shared guest image for the Unicorn comparison. Both targets ran on the same emulated MC68040.

The [54 accepted passes](doom-jit-idle.csv) used the unmodified application driver from commit `764007a9` and the [benchmark load checks](../run.py). Each process started after three consecutive two-second windows at or below 5% CPU. Mean CPU had to stay at or below 25% and peak CPU at or below 45%. Three runs exceeded the peak limit and were repeated. The regression test process was paused for this measurement window and resumed afterward.

The release ran first, then the candidate in reverse test order. Each DEMO1 series used eight passes of 35 ticks in one process. Warm results are the median of passes 3–7. DEMO3 measured all 2,134 ticks once per build and configuration in a fresh process. Times exclude setup and hashing. Every pass matched the expected tick range and 64,000-byte framebuffer hash. The benchmark driver, guest images and inputs were identical within each pair. The results describe this host and run, including asynchronous compilation.

## Separate comparison under load

**Diagnostic runs under sustained load on 17 December 2026.** The host reported 100% CPU utilization throughout, including other workloads and the CPU regression suite. Scheduling, clock speeds and the time available to the background compiler can change each result. These measurements do not meet the [idle benchmark protocol](../README.md) and should be kept separate from the website scores.

| Guest target | Test | 1.5.36 | Candidate | Wall speedup | Emulation thread CPU speedup |
| --- | --- | ---: | ---: | ---: | ---: |
| `-m68040` | DEMO1 warm | 4.504 s | 1.871 s | 2.41× | 2.26× |
| `-m68040` | DEMO3 | 274.924 s | 129.953 s | 2.12× | 2.14× |
| `-m68000` | DEMO1 warm | 3.014 s | 1.624 s | 1.86× | 1.78× |
| `-m68000` | DEMO3 | 216.113 s | 119.733 s | 1.80× | 1.83× |

The [raw results](doom-jit-loaded.csv) cover 36 passes. Each short series ran eight times in one process. Warm times are the medians of passes 3–7. Each full demo ran once in a fresh process. For both targets the candidate ran first on DEMO1 and second on DEMO3. All passes matched the reference frame size, SHA-256 and tick range. The two builds executed the same number of guest instructions on each workload.

### What changed

The candidate compiles register ADDX.L and SUBX.L, direct base-suppressed indexed long loads into registers and ST (An)+. It remembers unsupported roots until code or translation generations change, samples fewer overlapping forward trace starts and caches compiled links on their first use. These address the [profiled bottlenecks](../doom-profile-1.5.36.md). The comparison measures their combined effect.

| Full DEMO3, `-m68040` | 1.5.36 | Candidate |
| --- | ---: | ---: |
| Fallback instructions | 163,122,319 (7.34%) | 57,962,690 (2.61%) |
| Worker compilation failures | 176,597 | 12 |
| Exits to missing destinations inside a trace | 2,886,361 | 6,808 |
| Trace hits | 158,790,912 | 57,021,188 |
| Compiled traces | 8,144 | 5,178 |

The candidate rejects known unsupported roots before queuing them, so worker failures exclude those early rejections. Some costs remain. In the `-m68000` full demo the number of exits to missing destinations increased from 278 to 962, while total fallback instructions fell from 157.2 million to 52.2 million.

### Measurement details for the loaded runs

Both processes emulated an MC68040 on the same Ryzen 5 5600X with Windows x64, .NET 11 Release, affinity `0x500` (two physical cores) and `DOTNET_PROCESSOR_COUNT=2`. Both used the same [guest binaries](../results/1.5.36/engines.json) and [IWAD](../inputs.json). The driver was identical across the two builds. Only the core DLL changed.

The diagnostic driver read Windows `GetThreadTimes` for the emulation thread and the JIT counters around the timed work. The CSV column `seconds` measures wall time and `cpu` measures user plus kernel seconds on that thread, excluding background compiler CPU. The `failed`, `holes` and `hits` columns are changes in `AsyncWorkerCompilesFailed`, `V2SideExitGraphHole` and `TraceHits`. Initialization and hashing were outside the timed work.

| Assembly | SHA-256 |
| --- | --- |
| 1.5.36 NuGet | `c96811c192723846dadaadde8ac89ca558a83110df3b6d09a8966dca5e4f4cc6` |
| Candidate | `993a61bde6392183df7aa861c1e7b5cae3d7935a771583aa6f921f3b8a2ee7de` |
| Idle driver | `58443afef364bb68c7496d567ba1d37de2d60ce76528902537390bd2d2a94d84` |
| Diagnostic driver | `abfecfbdd52501f446cad76dfdcdba89db6d5ac937193a04984cb3f53fd5e5c5` |

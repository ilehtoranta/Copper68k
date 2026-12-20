# Doom native compilation by trace · Round 8 · 19 December 2026

**Keep the hot promotions. Move the no-growth check ahead of native compilation first.** In [9727ad2](https://github.com/ilehtoranta/Copper68k/commit/9727ad2e2730af3e2f4eb58c6a94a70dfabc41f3), initial Tier 0 traces accounted for **87.8%** of native compilation time before tick 250. Promotions consumed **8.7%** yet their installed versions executed 187.2 million guest instructions by tick 250 and 527.6 million on the third playback.

[Per-trace records](doom-jit-round8-traces.csv) · [Playback validation and CPU telemetry](doom-jit-round8-runs.csv) · [Previous fault handling experiment](doom-jit-round7.md)

## Where compiler time goes

Mean worker-thread CLR compilation milliseconds per process, grouped by the guest tick when the job started. These are additive compiler costs. Emulation runs concurrently, so wall-clock gains require a separate benchmark.

| Emitted tier | Jobs before 250 | Ticks 0–34 | Ticks 35–249 | Before 250 | Full first playback | Third-pass guest instructions from pre-250 versions |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 0 | 1,553.7 | 2,117.2 | 2,924.5 | 5,041.8 | 8,884.0 | 263.3 M |
| 1 | 9.0 | 204.3 | 0 | 204.3 | 2,305.6 | 3.9 M |
| 2 | 41.0 | 126.8 | 243.7 | 370.5 | 4,190.1 | 526.7 M |
| 3 | 14.7 | 42.7 | 84.9 | 127.6 | 783.6 | 0.9 M |
| **Total** | **1,618.3** | **2,491.0** | **3,253.1** | **5,744.1** | **16,163.2** | **794.8 M** |

The three pre-250 totals were 5,623, 5,939 and 5,670 ms. Promotions used 483, 489 and 523 ms respectively. Guest setup separately averaged 871 ms of compiler time. One pre-250 job per run crossed the boundary on average, accounting for 6.1 ms of work.

The worker can [expand a request by one tier](../../../Copper68k/M68kJitCore.cs#L5375). All emitted Tier 1 traces in the cold playback were initial Tier 0 requests. The pre-250 initial workload split into hot roots (3,035 ms), handoff targets (1,681 ms) and graph holes (530 ms). The remaining jobs were ordinary or pressure-driven promotions.

| Promotion request → emitted tier, before 250 | Installed ms | Rejected for no growth ms | Other uninstalled ms |
| --- | ---: | ---: | ---: |
| 1 → 2 | 333.3 | 26.2 | 11.0 |
| 2 → 3 | 18.6 | 23.2 | 0 |
| 3 → 3 | 11.3 | 70.8 | 3.7 |

The installer rejected **18 of 55.7** promotion attempts for no growth per run. Of the 498.1 ms spent promoting, 363.2 ms produced installed code. Two successful Tier 3 promotions alone handled 27.8 M guest instructions between ticks 35 and 250. Third-pass use can decline as later versions or other roots take over. Across the entire first playback, Tier 3 versions went on to execute 885.8 M instructions on pass three.

## Expensive roots

Each row describes a particular promoted version. Times are means per process for the indicated outcome. Guest instructions measure use of that version, not incremental speedup.

| Guest PC and nearest symbol | Result | Native ms | Finding |
| --- | --- | ---: | --- |
| `001A60` doom_strncasecmp | Tier 3 rejected | 42.2 | Four attempts at tick 0 in every run. Two Tier 2 and two Tier 3 requests all emitted 53 instructions and 10,607 IL bytes, matching the old instruction count. |
| `02A16C` R_RenderSegLoop | Tier 2 installed | 40.0 | 16 → 96 instructions. Started at tick 72 twice and 285 once. All three installed versions handled 98.0 M instructions on pass three. A redundant uninstalled build cost another 33.0 ms in series 3. |
| `00A348` HUlib_drawTextLine | Tier 2 installed | 20.3 | 16 → 61. Only 16 K instructions by tick 250, but 855 K on pass three. A candidate for lower priority during contention. |
| `010714` R_DrawSpan | Tier 3 installed | 18.6 | 20 → 52. Handled 9.45 M before tick 250. An earlier Tier 2 attempt failed to grow in all three runs. |
| `009DDA` V_MarkRect | Tier 2 installed | 12.3 | 16 → 32. Only 9,440 cold and 3,880 third-pass instructions. Compare with nearby `009DB6`, which handled 3.02 M on pass three. |
| `00FDEE` R_DrawColumn | Tier 3 installed | 11.3 | 25 → 42. Handled 18.32 M before tick 250. Preserve early eligibility. |
| `02FDE2` Lmuldf$2 | Tier 2 installed | 11.1 | 16 → 46 at tick 14. About 160 M on pass three. A later Tier 3 retry failed to grow every time. |

## Recommended experiments in order

1. **Reject non-expanding promotion plans before emission.** The [worker](../../../Copper68k/M68kJitCore.cs#L19860) prepares the delegate before the [installer](../../../Copper68k/M68kJitCore.cs#L17584) checks whether it expands the current trace. Capture the old instruction count alongside the existing range and compare against the planned trace using the same expansion predicate. Preserve the branch-pressure exception, fusion rules, generation checks and blocked-tier bookkeeping. Return a lightweight result for revalidation on the emulation thread. The observed no-growth cost was **120 ms before 250 and 565 ms over cold playback**, including 432 ms on Tier 3 across the full playback. A lower tier failing to grow must leave larger tiers eligible, as R_DrawSpan shows.
2. **Coalesce equivalent promotions through installation.** The [queue](../../../Copper68k/M68kJitCore.cs#L20276) drops the compiling key before the result is consumed. Requested tiers can also map to the same emitted tier. Check pending, compiling and completed equivalents against the live version, snapshot range, generation, epoch and promotion semantics. Retain the strongest pressure request. The repeated roots motivate testing both paths. This profile does not distinguish which race caused each repeat. Savings overlap step 1.
3. **Recheck demand before compiling expensive initial traces.** The largest opportunity by volume is Tier 0. Before tick 250, 149 installed versions costing **591 ms** retired zero guest instructions during the entire cold playback. P_LoadLineDefs alone accounted for 197 ms, followed by P_GroupLines at 53 ms and ST_loadGraphics at 52 ms. Only 27 ms remained completely unused across all phases. Prefer deprioritizing stale requests and retaining a quick retry when demand returns. Test limiting speculative expansion for transient hot roots under backlog. Avoid fixed PC rules.
4. **Prioritize repeated demand and recent exits over one-time bursts.** Initial Tier 0/1 versions retiring fewer than 1,000 instructions in each of the three playbacks cost **901 ms before 250** and **2,820 ms over the full cold playback**. These retrospective groups overlap step 3 and include versions superseded by successful promotions. Use them to evaluate a queue policy, never as direct savings estimates. In ticks 35–249, Tier 0 roots in R_StoreWallRange alone cost 349 ms across 94 jobs. Test stale handoff and graph-hole priorities while keeping high-demand renderer and arithmetic promotions eligible.

Compare each change separately against the standard uninstrumented build using rotated idle-screened runs. Check tick 35, tick 250, full cold time, fallback counts and both warm playbacks. Include the short DEMO1 check from round 7. A compiler-time reduction alone does not establish a playback improvement.

## Measurement and data dictionary

Three accepted fresh Windows x64 processes on a Ryzen 5 5600X, .NET 11 Release, affinity `0x44`, two logical CPUs, one compiler worker. Each ran the pinned MC68040 DEMO3 three times with compiled code retained. The [idle and contention checks](../README.md#detecting-contention-on-the-benchmark-cores) applied to the entire process. All nine passes matched the expected framebuffer hash, 2,134 ticks and 2,222,798,848 guest instructions. Summed trace instruction counts plus fallback matched each pass exactly. Instrumentation affects scheduling and throughput. Use the [round 7 baseline](doom-jit-round7.md) for uninstrumented elapsed time.

A disposable source copy measured current-thread `JitInfo.GetCompilationTime(true)` deltas around dynamic delegate creation and preparation. The trace CSV contains 14,888 prepared V2 versions across setup, playback and replays. `create`, `prepare` and `total` use 100 ns units. Creation recorded zero native compilation throughout. Tables use preparation, which may include incidental helper JIT. The broader per-job `total` from planning through preparation differed by under 1 ms per process before 250. These measurements exclude managed planning and IL emission elapsed time, unsuccessful plans without a delegate and other threads.

* `pc` is hexadecimal. Names use the nearest preceding text symbol from the matching ELF. `old` and `previous` describe the prior trace at the expansion check when available. `len` is planned guest instruction count and `il` is generated IL bytes. Loop, pure and short-limit flags describe installed versions only.
* `start`, `ready` and `install` sample guest progress at 2,048-instruction batch boundaries. −1 means setup, 2135 groups subsequent passes and their resets, and −2 means no installation observed. Only `noGrowth` identifies a confirmed rejection reason.
* Each version accumulated calls (`c`) and retired guest instructions (`i`). Suffixes Setup, 35, 250, End, Replay, Warm and Reset denote initial setup, ticks 0–34, 35–249, 250–2133, second playback, third playback and subsequent setups respectively. The three cold intervals are disjoint.

# Doom JIT comparison, round 5 · 18–19 December 2026

**The new JIT reached tick 35 of DEMO3 299 ms sooner, then took 1.253 s longer to finish a standard cold playback.** Its third playback took 1.335 s longer. Both the cold and third-playback ranges were completely separated from the previous JIT's in the standard runs.

## Standard runs

Each time is a median across three independent processes. Percentages compare elapsed time against the previous JIT using unrounded values. Positive values mean slower.

| Workload | Previous JIT | New JIT | Change | QEMU |
| --- | ---: | ---: | ---: | ---: |
| DEMO3 first playback | 16.818 s | 18.071 s | +7.4% | 11.648 s |
| DEMO3 second | 11.646 s | 13.448 s | +15.5% | 11.513 s |
| DEMO3 third | 11.881 s | 13.216 s | +11.2% | 11.519 s |
| DEMO1 first 35 ticks | 1.999 s | 1.943 s | −2.8% | 145.7 ms |
| DEMO1 warm 35 ticks | 232.8 ms | 233.7 ms | +0.4% | 138.3 ms |

QEMU finished **6.423 s ahead** of the new JIT cold and **1.697 s ahead** on the third pass. Including setup, the median sum of DEMO3 setup and first playback increased from 17.856 to 19.024 s. The separate short DEMO1 ranges overlap, so the small median differences there are inconclusive.

| DEMO3 seconds in series order | Previous JIT | New JIT | QEMU |
| --- | --- | --- | --- |
| First | 16.818, 17.395, 16.507 | 19.459, 18.071, 17.881 | 11.648, 11.742, 11.583 |
| Third | 11.564, 11.903, 11.881 | 13.216, 13.290, 13.184 | 11.519, 11.604, 11.517 |

The median **first minus third** within each process fell from 5.254 to 4.781 s. This difference is a poor measure of compilation savings on its own because the third playback also slowed down. The emulation thread used 13.172 CPU seconds on the third playback versus 11.766 before. It executed almost the same number of fallback instructions (321,033 versus 321,309). That points to an execution cost even after most code has been compiled.

## Cold compilation and coverage

These are separate instrumented DEMO3 processes. Intervals were calculated inside each process before taking medians. Medians do not necessarily add up.

| Cold DEMO3 | Previous JIT | New JIT | Change | QEMU |
| --- | ---: | ---: | ---: | ---: |
| Through tick 1 | 1.127 s | 1.116 s | −1.0% | 0.048 s |
| Through tick 35 | 2.675 s | 2.376 s | −11.2% | 0.126 s |
| Through tick 250 | 6.843 s | 7.088 s | +3.6% | 1.811 s |
| Tick 35 to 250 only | 4.168 s | 4.751 s | +14.0% | 1.685 s |
| After tick 250 | 11.164 s | 11.851 s | +6.2% | 9.821 s |
| Full instrumented playback | 18.007 s | 18.940 s | +5.2% | 11.618 s |

Every new run beat every previous run through tick 35. The lead had disappeared by tick 250 in two of three series. The new JIT took longer in the interval from tick 35 to 250 and again after tick 250 in all three series.

| Median checkpoint-run counter | Previous JIT | New JIT |
| --- | ---: | ---: |
| Fallback instructions by tick 35 | 1,355,948 | 1,215,077 |
| Installations by tick 35 | 526 | 659 |
| Fallback instructions by tick 250 | 2,237,678 | 1,777,827 |
| Installations by tick 250 | 1,309 | 1,876 |
| Peak queue depth including setup | 415 | 160 |
| Requests queued | 3,036 | 3,217 |
| All installations | 3,009 | 3,169 |
| Worker-expanded graphs | 428 | 850 |
| Reported worker compilation | 14.571 s | 12.760 s |
| Process-wide CLR compilation | 17.290 s | 16.052 s |
| Successful trace handoffs | 52.57 M | 65.16 M |

The worker counter fell **12.4%** and the CLR compilation timer fell **7.2%**. The first sums whole milliseconds per completed request and can include requests started during setup. The second covers native compilation across the process during playback, including runtime methods. Both overlap emulation and each other. Neither is time that can be subtracted from elapsed playback.

In the standard first playback, fallback instructions fell from 4.444 million to 2.604 million (−41.4%), yet main-thread CPU time rose from 15.656 to 17.422 s. Shorter traces can install sooner but require more transitions to cover the same guest work. The separate checkpoint runs recorded **12.59 million additional successful handoffs (+23.9%)**. The count alone cannot identify the cost of each transition.

## What changed when the cap returned to 32?

I ran a [separate control](doom-jit-round5-control.csv) using the new scheduling policy with just `BackloggedTier0TraceInstructions` changed from 16 to 32 in a private build. The experiment ran after the main series on the same host, with the same drivers and checks. It adds three fresh standard DEMO3 processes and three checkpoint processes.

| Median | Previous JIT | New JIT, 16 | Control, 32 |
| --- | ---: | ---: | ---: |
| Standard first playback | 16.818 s | 18.071 s | 17.476 s |
| Standard third playback | 11.881 s | 13.216 s | 11.767 s |
| Tick 35 | 2.675 s | 2.376 s | 2.788 s |
| Tick 250 | 6.843 s | 7.088 s | 6.338 s |
| Full checkpoint playback | 18.007 s | 18.940 s | 17.317 s |
| Worker compilation | 14.571 s | 12.760 s | 14.781 s |
| Successful handoffs | 52.57 M | 65.16 M | 51.33 M |

**The 16-instruction cap is the leading explanation for the warm regression.** All three 32-instruction control runs finished the third playback sooner than the fastest 16-instruction run. Restoring 32 cut the median by 1.449 s and removed most of the excess handoffs, despite increasing worker compilation time. It also cost 412 ms through tick 35. The control changed code layout and coverage along with transition count, so the timings cannot isolate handoff overhead alone.

The control took 3.9% longer than the previous JIT on standard cold playback and 1.0% less time warm. Those ranges overlap, and the control ran later. This does not establish a cold speedup for miss prioritization alone. For full-playback performance, keep the previous JIT as the reference. The next experiment should test whether hot short traces can expand once the queue drains, with tick 35 and third playback both measured.

## Reproduction and limits

The [main results and CPU telemetry](doom-jit-round5.csv) include 27 accepted processes (108 playbacks) and 11 rejected processes (20 playbacks). The control file includes 12 accepted playbacks and six rejected ones. Select `accepted=1`. The two builds are the [previous JIT](doom-jit-round4.md) and that JIT with repeated-miss priority boosts and a 16-instruction cap on initial direct-RAM Tier 0 hot-root and handoff traces under backlog. Both changes ran together in the main comparison.

* Windows x64, Ryzen 5 5600X, affinity `0x44` on logical CPUs 2 and 6, .NET 11 Release, `DOTNET_PROCESSOR_COUNT=2`, one background compiler. QEMU 11.1.0 virt with one TCG vCPU. Engine order rotated across three fresh processes per engine per workload. Each process began after three consecutive two-second windows at or below 5% host CPU. The [harness](../README.md#detecting-contention-on-the-benchmark-cores) rejects whole processes on excess host or sibling load, unrelated work on the benchmark CPUs or excessive time off CPU.
* Standard DEMO3 processes replayed all 2,134 ticks three times. DEMO1 used the separate 35-tick workload, with its first tick in setup. Each of its eight-pass processes contributes the first playback and the median of zero-based passes 3–7 for warm timing. Guest RAM and CPU state reset between passes with compiled code retained. Playback excludes process startup and guest setup. The compiler can carry work over from setup.
* Separate single-playback DEMO3 processes measured checkpoints. The JIT driver read the guest tick word at batch boundaries (up to 2,048 instructions). QEMU used debugger stops around the guest loop at `$02F8A8` and `$02F8B2`, verified each tick through 250 and summed timed continue-to-stop intervals. Extra debugger round trips add overhead. Use the standard series for full-playback comparisons.
* Both JITs shared the same driver within each series. The pinned MC68040 guest binaries and shareware IWAD passed hash checks. All recorded runs matched the reference ticks and 64,000-byte framebuffer hash for their demo. JIT instruction totals matched 2,222,798,848 for DEMO3 and 35,196,928 for DEMO1.

| Binary | SHA-256 |
| --- | --- |
| Previous Copper68k.dll | `d24d533b2e92072f20889002ee7a89661b88e335afc87a4dad9169ec3042d87d` |
| New Copper68k.dll | `3f48d6a121416687848991449641d79e9384f2189771f827d25d51f6018c76b4` |
| Standard driver | `a2a7b45079cd34b04080c78cd61ad7be705072bfe048a7c799bcb5350ebb542c` |
| Checkpoint driver | `65e1c34c3f446cd1b111645d8ac490cde2ea3e70f4466a8d8e79f8e88157a528` |
| QEMU | `c53520b74010e112abfdeb845ca6095df167747f38b08f0252b114af06b935c8` |
| 32-instruction control Copper68k.dll | `8314c51af5911813f9d78b5b53057cb2bddb1d444b411af15f25a07a88450a96` |
